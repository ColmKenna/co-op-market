using System.Net.Mail;
using CoopMarket.Api.Modules.Commerce.Data;
using CoopMarket.Api.Places;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;

namespace CoopMarket.Api.Modules.Commerce;

/// <summary>Holds a member's marketplace roles, their shared business profile and its change history.</summary>
internal sealed class CommerceProfiles(CommerceDbContext db, PlaceDirectory places, TimeProvider clock) : ICommerceDirectory
{
    private const int MaxChangeHistory = 50;

    public async Task<HeldRoles> GetHeldRolesAsync(Guid memberId, CancellationToken cancellationToken)
    {
        List<MemberRole> roles = await db.MemberRoles.AsNoTracking()
            .Where(role => role.MemberId == memberId)
            .OrderBy(role => role.Role)
            .ToListAsync(cancellationToken);
        return new HeldRoles(
            [.. roles.Select(role => role.Role)],
            roles.FirstOrDefault(role => role.IsDefault)?.Role);
    }

    public Task<List<VisibleSeller>> VisibleSellersAsync(Guid[] businessIds, CancellationToken token) =>
        (from business in db.Businesses.AsNoTracking()
         join role in db.MemberRoles on business.OwnerMemberId equals role.MemberId
         where businessIds.Contains(business.Id) && business.IsComplete && !business.IsHidden &&
               (role.Role == CommerceRole.Wholesaler || role.Role == CommerceRole.Retailer)
         select new VisibleSeller(business.Id, role.Role, business.Name, business.ContactEmail,
             business.IsNotVatRegistered, business.VatNumber, business.AddressLine1, business.AddressLine2,
             business.Place, business.Postcode, role.AddedAtUtc, business.Phone)).ToListAsync(token);

    public Task<Dictionary<Guid, Guid>> FindOwnersAsync(Guid[] businessIds, CancellationToken token) =>
        db.Businesses.Where(business => businessIds.Contains(business.Id))
            .ToDictionaryAsync(business => business.Id, business => business.OwnerMemberId, token);

    public Task<SellerBusiness?> FindBusinessAsync(Guid memberId, CancellationToken token) =>
        db.Businesses.AsNoTracking().Where(b => b.OwnerMemberId == memberId)
            .Select(b => new SellerBusiness(b.Id, b.Name, b.IsComplete, b.IsHidden, b.IsNotVatRegistered)).SingleOrDefaultAsync(token);

    public Task<SellerBusiness?> FindRepresentedAsync(Guid businessId, Guid salespersonId, CancellationToken token) =>
        db.Businesses.AsNoTracking()
            .Where(b => b.Id == businessId && db.Affiliations.Any(affiliation =>
                affiliation.BusinessId == b.Id && affiliation.SalespersonMemberId == salespersonId &&
                affiliation.Status == AffiliationStatus.Accepted))
            .Select(b => new SellerBusiness(b.Id, b.Name, b.IsComplete, b.IsHidden, b.IsNotVatRegistered)).SingleOrDefaultAsync(token);

    // Seller roles can be chosen before the first business form is saved. Never overwrite
    // a profile saved concurrently with the first product.
    public async Task<SellerBusiness> EnsureBusinessAsync(Guid memberId, CancellationToken token)
    {
        if (await FindBusinessAsync(memberId, token) is { } existing)
            return existing;

        DateTimeOffset now = clock.GetUtcNow();
        var business = new Business
        {
            Id = Guid.NewGuid(), OwnerMemberId = memberId, CreatedAtUtc = now, UpdatedAtUtc = now
        };
        db.Businesses.Add(business);
        db.BusinessChanges.Add(NewChange(business, memberId, now, "Created"));
        try
        {
            await db.SaveChangesAsync(token);
            return new SellerBusiness(business.Id, business.Name, false, false, false);
        }
        catch (DbUpdateException error) when (SqlErrorChecks.IsDuplicateIndexKey(error))
        {
            db.ChangeTracker.Clear();
            if (await FindBusinessAsync(memberId, token) is { } created)
                return created;
            throw;
        }
    }

    public async Task<CommerceProfileSnapshot> GetAsync(Guid memberId, CancellationToken cancellationToken)
    {
        List<MemberRole> roles = await db.MemberRoles.AsNoTracking()
            .Where(role => role.MemberId == memberId)
            .OrderBy(role => role.Role)
            .ToListAsync(cancellationToken);
        Business? business = await db.Businesses.AsNoTracking()
            .SingleOrDefaultAsync(profile => profile.OwnerMemberId == memberId, cancellationToken);
        return ToSnapshot(memberId, roles, business);
    }

    public async Task<CommerceSaveResult<CommerceProfileSnapshot>> SaveRolesAsync(
        Guid memberId, IReadOnlyList<CommerceRole> requestedRoles, CommerceRole? defaultRole,
        CancellationToken cancellationToken)
    {
        CommerceRole[] requested = [.. requestedRoles.Distinct().OrderBy(role => (int)role)];
        if (requested.Length == 0)
            return CommerceSaveResult<CommerceProfileSnapshot>.Invalid("roles", "Choose at least one role.");

        return await db.Database.CreateExecutionStrategy().ExecuteAsync(async () =>
        {
            while (true)
            {
                db.ChangeTracker.Clear();
                // Explicit transaction so clearing the previous default and setting the new one happen together.
                await using IDbContextTransaction transaction = await db.Database.BeginTransactionAsync(cancellationToken);
                List<MemberRole> existing = await db.MemberRoles
                    .Where(role => role.MemberId == memberId)
                    .OrderBy(role => role.Role)
                    .ToListAsync(cancellationToken);

                if (existing.Any(role => !requested.Contains(role.Role)))
                    return CommerceSaveResult<CommerceProfileSnapshot>.Invalid("roles", "Roles can be added, not removed.");

                CommerceRole? resolvedDefault = ResolveDefaultRole(requested, defaultRole, out Dictionary<string, string[]>? errors);
                if (errors is not null)
                    return CommerceSaveResult<CommerceProfileSnapshot>.Invalid(errors);

                DateTimeOffset now = clock.GetUtcNow();
                bool clearedDefault = false;
                foreach (MemberRole role in existing)
                {
                    bool shouldBeDefault = role.Role == resolvedDefault;
                    if (role.IsDefault && !shouldBeDefault)
                    {
                        role.IsDefault = false;
                        clearedDefault = true;
                    }
                }

                try
                {
                    // Flush the cleared flag before setting IsDefault = 1 on another row (IX_MemberRoles_OneDefault).
                    if (clearedDefault)
                        await db.SaveChangesAsync(cancellationToken);

                    foreach (MemberRole role in existing)
                        role.IsDefault = role.Role == resolvedDefault;

                    HashSet<CommerceRole> existingSet = existing.Select(role => role.Role).ToHashSet();
                    foreach (CommerceRole role in requested)
                    {
                        if (existingSet.Contains(role))
                            continue;

                        var added = new MemberRole
                        {
                            MemberId = memberId,
                            Role = role,
                            IsDefault = role == resolvedDefault,
                            AddedAtUtc = now
                        };
                        db.MemberRoles.Add(added);
                        existing.Add(added);
                    }

                    await db.SaveChangesAsync(cancellationToken);
                    await transaction.CommitAsync(cancellationToken);

                    Business? business = await db.Businesses.AsNoTracking()
                        .SingleOrDefaultAsync(profile => profile.OwnerMemberId == memberId, cancellationToken);
                    return CommerceSaveResult<CommerceProfileSnapshot>.Ok(
                        ToSnapshot(memberId, [.. existing.OrderBy(role => role.Role)], business));
                }
                catch (DbUpdateException error) when (SqlErrorChecks.IsDuplicateKey(error))
                {
                    await transaction.RollbackAsync(cancellationToken);
                }
                catch (DbUpdateConcurrencyException)
                {
                    await transaction.RollbackAsync(cancellationToken);
                }
            }
        });
    }

    public async Task<CommerceSaveResult<BusinessProfileSnapshot>> SaveBusinessAsync(
        Guid memberId, BusinessProfileInput input, CancellationToken cancellationToken)
    {
        if (!await HasBusinessRoleAsync(memberId, cancellationToken))
            return CommerceSaveResult<BusinessProfileSnapshot>.Forbidden();

        Dictionary<string, string[]> errors = ValidateBusinessInput(input, places, out NormalizedBusiness normalized);
        if (errors.Count > 0)
            return CommerceSaveResult<BusinessProfileSnapshot>.Invalid(errors);

        while (true)
        {
            Business? business = await db.Businesses
                .SingleOrDefaultAsync(profile => profile.OwnerMemberId == memberId, cancellationToken);
            DateTimeOffset now = clock.GetUtcNow();

            if (business is null)
            {
                business = new Business
                {
                    Id = Guid.NewGuid(),
                    OwnerMemberId = memberId,
                    CreatedAtUtc = now,
                    UpdatedAtUtc = now
                };
                Apply(business, normalized);
                db.Businesses.Add(business);
                db.BusinessChanges.Add(NewChange(business, memberId, now, "Created"));
            }
            else
            {
                List<string> changed = DescribeChanges(business, normalized);
                if (changed.Count == 0)
                    return CommerceSaveResult<BusinessProfileSnapshot>.Ok(ToBusinessSnapshot(business));

                Apply(business, normalized);
                business.UpdatedAtUtc = now;
                db.BusinessChanges.Add(NewChange(business, memberId, now, string.Join(", ", changed)));
            }

            try
            {
                await db.SaveChangesAsync(cancellationToken);
                return CommerceSaveResult<BusinessProfileSnapshot>.Ok(ToBusinessSnapshot(business));
            }
            catch (DbUpdateException error) when (SqlErrorChecks.IsDuplicateIndexKey(error))
            {
                db.ChangeTracker.Clear();
            }
            catch (DbUpdateConcurrencyException)
            {
                db.ChangeTracker.Clear();
            }
        }
    }

    /// <returns>The newest changes to the member's business profile, or null when they don't hold a business role.</returns>
    public async Task<IReadOnlyList<BusinessChangeSnapshot>?> GetBusinessChangesAsync(
        Guid memberId, CancellationToken cancellationToken)
    {
        if (!await HasBusinessRoleAsync(memberId, cancellationToken))
            return null;

        Guid? businessId = await db.Businesses.AsNoTracking()
            .Where(profile => profile.OwnerMemberId == memberId)
            .Select(profile => (Guid?)profile.Id)
            .SingleOrDefaultAsync(cancellationToken);
        if (businessId is not { } id)
            return [];

        return await db.BusinessChanges.AsNoTracking()
            .Where(change => change.BusinessId == id)
            .OrderByDescending(change => change.ChangedAtUtc)
            .Take(MaxChangeHistory)
            .Select(change => new BusinessChangeSnapshot(
                change.Id,
                change.ChangedAtUtc,
                change.ChangedFields,
                change.Name,
                change.ContactEmail,
                change.IsNotVatRegistered,
                change.VatNumber,
                change.AddressLine1,
                change.AddressLine2,
                change.Place,
                change.Postcode,
                change.IsComplete,
                change.Phone))
            .ToListAsync(cancellationToken);
    }

    public Task SetHiddenAsync(Guid memberId, bool isHidden, CancellationToken cancellationToken) =>
        db.Businesses.Where(business => business.OwnerMemberId == memberId && business.IsHidden != isHidden)
            .ExecuteUpdateAsync(update => update.SetProperty(business => business.IsHidden, isHidden), cancellationToken);

    public async Task EraseAsync(Guid memberId, CancellationToken cancellationToken)
    {
        // Delete affiliations first because Businesses uses DeleteBehavior.Restrict.
        await db.Affiliations
            .Where(affiliation => affiliation.WholesalerMemberId == memberId || affiliation.SalespersonMemberId == memberId)
            .ExecuteDeleteAsync(cancellationToken);
        await db.BusinessChanges
            .Where(change => change.ChangedByMemberId == memberId ||
                             db.Businesses.Any(business => business.Id == change.BusinessId && business.OwnerMemberId == memberId))
            .ExecuteDeleteAsync(cancellationToken);
        await db.Businesses.Where(business => business.OwnerMemberId == memberId).ExecuteDeleteAsync(cancellationToken);
        await db.MemberRoles.Where(role => role.MemberId == memberId).ExecuteDeleteAsync(cancellationToken);
    }

    private Task<bool> HasBusinessRoleAsync(Guid memberId, CancellationToken cancellationToken) =>
        db.MemberRoles.AsNoTracking()
            .AnyAsync(
                role => role.MemberId == memberId &&
                        (role.Role == CommerceRole.Wholesaler || role.Role == CommerceRole.Retailer),
                cancellationToken);

    private static CommerceRole? ResolveDefaultRole(
        CommerceRole[] requested, CommerceRole? defaultRole, out Dictionary<string, string[]>? errors)
    {
        errors = null;
        if (requested.Length == 1)
        {
            if (defaultRole is null || defaultRole == requested[0])
                return requested[0];

            errors = new Dictionary<string, string[]>
            {
                ["defaultRole"] = ["Choose one of your selected roles to start in."]
            };
            return null;
        }

        if (defaultRole is { } chosen && requested.Contains(chosen))
            return chosen;

        errors = new Dictionary<string, string[]>
        {
            ["defaultRole"] = ["Choose which role to start in."]
        };
        return null;
    }

    private static Dictionary<string, string[]> ValidateBusinessInput(
        BusinessProfileInput input, PlaceDirectory places, out NormalizedBusiness normalized)
    {
        var errors = new Dictionary<string, string[]>();

        string name = input.Name?.Trim() ?? "";
        if (name.Length > Business.NameMaxLength)
            errors["name"] = [$"Enter a business name of up to {Business.NameMaxLength} characters."];

        string contactEmail = input.ContactEmail?.Trim() ?? "";
        if (contactEmail.Length > Business.ContactEmailMaxLength)
            errors["contactEmail"] = [$"Enter an email address of up to {Business.ContactEmailMaxLength} characters."];
        else if (contactEmail.Length > 0 && !IsValidEmail(contactEmail))
            errors["contactEmail"] = ["Enter a valid email address."];

        string? vatNumber = null;
        if (input.IsNotVatRegistered)
        {
            if (!string.IsNullOrWhiteSpace(input.VatNumber))
                errors["vatNumber"] = ["Clear the VAT number if you aren't registered for VAT."];
        }
        else if (!string.IsNullOrWhiteSpace(input.VatNumber))
        {
            if (!VatNumberValidator.TryNormalize(input.VatNumber, out string validVat))
                errors["vatNumber"] =
                [
                    "Enter a valid Irish (IE) or Northern Ireland/UK (XI or GB) VAT number, or tick that you aren't registered for VAT."
                ];
            else
                vatNumber = validVat;
        }

        string addressLine1 = input.AddressLine1?.Trim() ?? "";
        if (addressLine1.Length > Business.AddressLineMaxLength)
            errors["addressLine1"] = [$"Enter an address line of up to {Business.AddressLineMaxLength} characters."];

        string? addressLine2 = NullIfBlank(input.AddressLine2);
        if (addressLine2 is not null && addressLine2.Length > Business.AddressLineMaxLength)
            errors["addressLine2"] = [$"Enter an address line of up to {Business.AddressLineMaxLength} characters."];

        string place = "";
        string rawPlace = input.Place?.Trim() ?? "";
        if (rawPlace.Length > 0)
        {
            if (places.Find(rawPlace) is { } area)
                place = area.Name;
            else
                errors["place"] = [PlacesEndpoints.Unknown];
        }

        string? postcode = NullIfBlank(input.Postcode)?.ToUpperInvariant();
        if (postcode is not null && postcode.Length > Business.PostcodeMaxLength)
            errors["postcode"] = [$"Enter a postcode of up to {Business.PostcodeMaxLength} characters."];

        string? phone = NullIfBlank(input.Phone);
        if (phone is not null && !PhoneNumber.IsValid(phone))
            errors["phone"] = [PhoneNumber.Error];

        normalized = new NormalizedBusiness(
            name, contactEmail, input.IsNotVatRegistered, vatNumber, addressLine1, addressLine2, place, postcode,
            phone);
        return errors;
    }

    private static bool IsValidEmail(string email) =>
        !email.Any(char.IsWhiteSpace) &&
        MailAddress.TryCreate(email, out MailAddress? parsed) &&
        string.Equals(parsed.Address, email, StringComparison.Ordinal) &&
        parsed.Host.Contains('.');

    private static string? NullIfBlank(string? value)
    {
        string trimmed = value?.Trim() ?? "";
        return trimmed.Length == 0 ? null : trimmed;
    }

    private static void Apply(Business business, NormalizedBusiness normalized)
    {
        business.Name = normalized.Name;
        business.ContactEmail = normalized.ContactEmail;
        business.IsNotVatRegistered = normalized.IsNotVatRegistered;
        business.VatNumber = normalized.VatNumber;
        business.AddressLine1 = normalized.AddressLine1;
        business.AddressLine2 = normalized.AddressLine2;
        business.Place = normalized.Place;
        business.Postcode = normalized.Postcode;
        business.Phone = normalized.Phone;
        business.IsComplete = business.MissingFields().Count == 0;
    }

    private static List<string> DescribeChanges(Business existing, NormalizedBusiness next)
    {
        List<string> changed = [];
        if (!string.Equals(existing.Name, next.Name, StringComparison.Ordinal))
            changed.Add("Name");
        if (!string.Equals(existing.ContactEmail, next.ContactEmail, StringComparison.Ordinal))
            changed.Add("Contact email");
        if (existing.IsNotVatRegistered != next.IsNotVatRegistered)
            changed.Add("VAT registration");
        if (!string.Equals(existing.VatNumber, next.VatNumber, StringComparison.Ordinal))
            changed.Add("VAT number");
        if (!string.Equals(existing.AddressLine1, next.AddressLine1, StringComparison.Ordinal))
            changed.Add("Address line 1");
        if (!string.Equals(existing.AddressLine2, next.AddressLine2, StringComparison.Ordinal))
            changed.Add("Address line 2");
        if (!string.Equals(existing.Place, next.Place, StringComparison.Ordinal))
            changed.Add("Town or village");
        if (!string.Equals(existing.Postcode, next.Postcode, StringComparison.Ordinal))
            changed.Add("Postcode");
        if (!string.Equals(existing.Phone, next.Phone, StringComparison.Ordinal))
            changed.Add("Phone number");
        return changed;
    }

    private static BusinessChange NewChange(Business business, Guid memberId, DateTimeOffset now, string changedFields) =>
        new()
        {
            Id = Guid.NewGuid(),
            BusinessId = business.Id,
            ChangedByMemberId = memberId,
            ChangedAtUtc = now,
            ChangedFields = changedFields,
            Name = business.Name,
            ContactEmail = business.ContactEmail,
            IsNotVatRegistered = business.IsNotVatRegistered,
            VatNumber = business.VatNumber,
            AddressLine1 = business.AddressLine1,
            AddressLine2 = business.AddressLine2,
            Place = business.Place,
            Postcode = business.Postcode,
            Phone = business.Phone,
            IsComplete = business.IsComplete
        };

    private static CommerceProfileSnapshot ToSnapshot(Guid memberId, List<MemberRole> roles, Business? business)
    {
        CommerceRole[] roleList = [.. roles.Select(role => role.Role)];
        CommerceRole? defaultRole = roles.FirstOrDefault(role => role.IsDefault)?.Role;
        return new CommerceProfileSnapshot(
            memberId,
            roleList,
            defaultRole,
            CommerceRoles.NeedsBusinessProfile(roleList),
            business is null ? null : ToBusinessSnapshot(business));
    }

    private static BusinessProfileSnapshot ToBusinessSnapshot(Business business) =>
        new(
            business.Id,
            business.Name,
            business.ContactEmail,
            business.IsNotVatRegistered,
            business.VatNumber,
            business.AddressLine1,
            business.AddressLine2,
            business.Place,
            business.Postcode,
            business.IsComplete,
            business.MissingFields(),
            business.CreatedAtUtc,
            business.UpdatedAtUtc,
            business.Phone);

    private sealed record NormalizedBusiness(
        string Name, string ContactEmail, bool IsNotVatRegistered, string? VatNumber,
        string AddressLine1, string? AddressLine2, string Place, string? Postcode, string? Phone);
}

internal sealed record BusinessProfileInput(
    string? Name, string? ContactEmail, bool IsNotVatRegistered, string? VatNumber,
    string? AddressLine1, string? AddressLine2, string? Place, string? Postcode, string? Phone);

internal sealed record BusinessProfileSnapshot(
    Guid Id, string Name, string ContactEmail, bool IsNotVatRegistered, string? VatNumber,
    string AddressLine1, string? AddressLine2, string Place, string? Postcode,
    bool IsComplete, IReadOnlyList<string> MissingFields, DateTimeOffset CreatedAtUtc, DateTimeOffset UpdatedAtUtc,
    string? Phone);

internal sealed record BusinessChangeSnapshot(
    Guid Id, DateTimeOffset ChangedAtUtc, string ChangedFields, string Name, string ContactEmail,
    bool IsNotVatRegistered, string? VatNumber, string AddressLine1, string? AddressLine2,
    string Place, string? Postcode, bool IsComplete, string? Phone);

internal sealed record CommerceProfileSnapshot(
    Guid MemberId, IReadOnlyList<CommerceRole> Roles, CommerceRole? DefaultRole, bool NeedsBusinessProfile,
    BusinessProfileSnapshot? Business);

internal sealed class CommerceSaveResult<T> where T : class
{
    private CommerceSaveResult(T? value, Dictionary<string, string[]>? errors, bool isForbidden)
    {
        Value = value;
        Errors = errors;
        IsForbidden = isForbidden;
    }

    public T? Value { get; }
    public Dictionary<string, string[]>? Errors { get; }
    public bool IsForbidden { get; }

    public static CommerceSaveResult<T> Ok(T value) => new(value, null, false);
    public static CommerceSaveResult<T> Forbidden() => new(null, null, true);
    public static CommerceSaveResult<T> Invalid(Dictionary<string, string[]> errors) => new(null, errors, false);
    public static CommerceSaveResult<T> Invalid(string field, string message) => new(null, new() { [field] = [message] }, false);
}
