using CoopMarket.Api.Modules.Commerce.Data;
using CoopMarket.Api.Places;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;

namespace CoopMarket.Api.Modules.Commerce;

/// <summary>Holds a member's marketplace roles, their shared business profile and its change history.</summary>
internal sealed class CommerceProfiles(CommerceDbContext db, PlaceDirectory places, TimeProvider clock) : ICommerceDirectory
{
    private const int MaxChangeHistory = 50;
    private readonly Dictionary<Guid, HeldRoles> _held = [];

    public async Task<HeldRoles> GetHeldRolesAsync(Guid memberId, CancellationToken cancellationToken)
    {
        if (_held.TryGetValue(memberId, out var cached))
            return cached;

        var roles = await db.MemberRoles.AsNoTracking()
            .Where(role => role.MemberId == memberId)
            .OrderBy(role => role.Role)
            .Select(role => new { role.Role, role.IsDefault })
            .ToListAsync(cancellationToken);
        return _held[memberId] = new HeldRoles(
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
        HeldRoles roles = await GetHeldRolesAsync(memberId, cancellationToken);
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
                if (await TrySaveRolesAttemptAsync(memberId, requested, defaultRole, cancellationToken) is { } result)
                    return result;
            }
        });
    }

    public async Task<CommerceSaveResult<BusinessProfileSnapshot>> SaveBusinessAsync(
        Guid memberId, BusinessProfileInput input, CancellationToken cancellationToken)
    {
        if (!await HasBusinessRoleAsync(memberId, cancellationToken))
            return CommerceSaveResult<BusinessProfileSnapshot>.Forbidden();

        Dictionary<string, string[]> errors = BusinessProfileValidator.Validate(input, places, out NormalizedBusiness normalized);
        if (errors.Count > 0)
            return CommerceSaveResult<BusinessProfileSnapshot>.Invalid(errors);

        while (true)
        {
            if (await TrySaveBusinessAttemptAsync(memberId, normalized, cancellationToken) is { } result)
                return result;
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
        // Delete calendar entries, outreach messages, opportunities, meeting requests and affiliations first because Businesses may be referenced without cascade.
        await db.SalespersonCalendarEntries
            .Where(entry => entry.SalespersonMemberId == memberId)
            .ExecuteDeleteAsync(cancellationToken);
        await db.LocationVisits
            .Where(visit => visit.SalespersonMemberId == memberId ||
                            db.Businesses.Any(business =>
                                business.Id == visit.WholesalerBusinessId && business.OwnerMemberId == memberId))
            .ExecuteDeleteAsync(cancellationToken);
        await db.SalespersonLocationAssignments
            .Where(assignment => assignment.SalespersonMemberId == memberId ||
                                 db.Businesses.Any(business =>
                                     business.Id == assignment.WholesalerBusinessId && business.OwnerMemberId == memberId))
            .ExecuteDeleteAsync(cancellationToken);
        await db.TradeLocations
            .Where(location => location.PrimarySalespersonMemberId == memberId)
            .ExecuteUpdateAsync(update => update
                .SetProperty(location => location.PrimarySalespersonMemberId, (Guid?)null)
                .SetProperty(location => location.PrimaryAssignedAtUtc, (DateTimeOffset?)null)
                .SetProperty(location => location.PrimaryAssignedByMemberId, (Guid?)null),
                cancellationToken);
        await db.TradeLocations
            .Where(location => db.Businesses.Any(business =>
                business.Id == location.WholesalerBusinessId && business.OwnerMemberId == memberId))
            .ExecuteDeleteAsync(cancellationToken);
        await db.SalesTerritoryAssignmentAudits
            .Where(audit => audit.SalespersonMemberId == memberId || audit.ActorMemberId == memberId ||
                            db.Businesses.Any(business =>
                                business.Id == audit.WholesalerBusinessId && business.OwnerMemberId == memberId))
            .ExecuteDeleteAsync(cancellationToken);
        await db.SalesTerritoryAssignments
            .Where(assignment => assignment.SalespersonMemberId == memberId || assignment.AssignedByMemberId == memberId ||
                                 db.Businesses.Any(business =>
                                     business.Id == assignment.WholesalerBusinessId && business.OwnerMemberId == memberId))
            .ExecuteDeleteAsync(cancellationToken);
        await db.SalesTerritories
            .Where(territory => db.Businesses.Any(business =>
                business.Id == territory.WholesalerBusinessId && business.OwnerMemberId == memberId))
            .ExecuteDeleteAsync(cancellationToken);
        await db.SalesCoachingNotes
            .Where(note => note.AuthorMemberId == memberId || note.SalespersonMemberId == memberId ||
                           db.Businesses.Any(business => business.Id == note.WholesalerBusinessId && business.OwnerMemberId == memberId))
            .ExecuteDeleteAsync(cancellationToken);
        await db.ProductOutreachMessages
            .Where(message => message.SalespersonMemberId == memberId || message.RetailerMemberId == memberId ||
                              db.Businesses.Any(business =>
                                  (business.Id == message.WholesalerBusinessId || business.Id == message.RetailerBusinessId) &&
                                  business.OwnerMemberId == memberId))
            .ExecuteDeleteAsync(cancellationToken);
        await db.SalesOpportunities
            .Where(opp => opp.SalespersonMemberId == memberId ||
                          db.Businesses.Any(business =>
                              (business.Id == opp.WholesalerBusinessId || business.Id == opp.RetailerBusinessId) &&
                              business.OwnerMemberId == memberId))
            .ExecuteDeleteAsync(cancellationToken);
        await db.MeetingRequests
            .Where(meeting => meeting.SalespersonMemberId == memberId || meeting.RetailerMemberId == memberId ||
                              db.Businesses.Any(business => business.Id == meeting.WholesalerBusinessId && business.OwnerMemberId == memberId))
            .ExecuteDeleteAsync(cancellationToken);
        await db.Affiliations
            .Where(affiliation => affiliation.WholesalerMemberId == memberId || affiliation.SalespersonMemberId == memberId)
            .ExecuteDeleteAsync(cancellationToken);
        await db.BusinessChanges
            .Where(change => change.ChangedByMemberId == memberId ||
                             db.Businesses.Any(business => business.Id == change.BusinessId && business.OwnerMemberId == memberId))
            .ExecuteDeleteAsync(cancellationToken);
        await db.Businesses.Where(business => business.OwnerMemberId == memberId).ExecuteDeleteAsync(cancellationToken);
        await db.MemberRoles.Where(role => role.MemberId == memberId).ExecuteDeleteAsync(cancellationToken);
        _held.Remove(memberId);
    }

    internal static CommerceRole? ResolveDefaultRole(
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

    private async Task<CommerceSaveResult<CommerceProfileSnapshot>?> TrySaveRolesAttemptAsync(
        Guid memberId, CommerceRole[] requested, CommerceRole? defaultRole, CancellationToken cancellationToken)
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

        try
        {
            await ClearPreviousDefaultAsync(existing, resolvedDefault, cancellationToken);
            ApplyRoleChanges(memberId, existing, requested, resolvedDefault, clock.GetUtcNow());

            await db.SaveChangesAsync(cancellationToken);
            await transaction.CommitAsync(cancellationToken);
            _held[memberId] = new HeldRoles(requested, resolvedDefault);

            Business? business = await db.Businesses.AsNoTracking()
                .SingleOrDefaultAsync(profile => profile.OwnerMemberId == memberId, cancellationToken);
            return CommerceSaveResult<CommerceProfileSnapshot>.Ok(
                ToSnapshot(memberId, _held[memberId], business));
        }
        catch (DbUpdateException error) when (SqlErrorChecks.IsDuplicateKey(error))
        {
            await transaction.RollbackAsync(cancellationToken);
            return null;
        }
        catch (DbUpdateConcurrencyException)
        {
            await transaction.RollbackAsync(cancellationToken);
            return null;
        }
    }

    private async Task ClearPreviousDefaultAsync(
        List<MemberRole> existing, CommerceRole? resolvedDefault, CancellationToken cancellationToken)
    {
        bool clearedDefault = false;
        foreach (MemberRole role in existing)
        {
            if (role.IsDefault && role.Role != resolvedDefault)
            {
                role.IsDefault = false;
                clearedDefault = true;
            }
        }

        // Flush the cleared flag before setting IsDefault = 1 on another row (IX_MemberRoles_OneDefault).
        if (clearedDefault)
            await db.SaveChangesAsync(cancellationToken);
    }

    private void ApplyRoleChanges(
        Guid memberId, List<MemberRole> existing, CommerceRole[] requested, CommerceRole? resolvedDefault,
        DateTimeOffset now)
    {
        foreach (MemberRole role in existing)
            role.IsDefault = role.Role == resolvedDefault;

        HashSet<CommerceRole> existingSet = [.. existing.Select(role => role.Role)];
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
    }

    private async Task<CommerceSaveResult<BusinessProfileSnapshot>?> TrySaveBusinessAttemptAsync(
        Guid memberId, NormalizedBusiness normalized, CancellationToken cancellationToken)
    {
        Business? business = await db.Businesses
            .SingleOrDefaultAsync(profile => profile.OwnerMemberId == memberId, cancellationToken);
        DateTimeOffset now = clock.GetUtcNow();

        if (business is null)
            business = CreateNewBusiness(memberId, normalized, now);
        else if (!TryUpdateBusiness(business, memberId, normalized, now))
            return CommerceSaveResult<BusinessProfileSnapshot>.Ok(ToBusinessSnapshot(business));

        try
        {
            await db.SaveChangesAsync(cancellationToken);
            return CommerceSaveResult<BusinessProfileSnapshot>.Ok(ToBusinessSnapshot(business));
        }
        catch (DbUpdateException error) when (SqlErrorChecks.IsDuplicateIndexKey(error))
        {
            db.ChangeTracker.Clear();
            return null;
        }
        catch (DbUpdateConcurrencyException)
        {
            db.ChangeTracker.Clear();
            return null;
        }
    }

    private Business CreateNewBusiness(Guid memberId, NormalizedBusiness normalized, DateTimeOffset now)
    {
        var business = new Business
        {
            Id = Guid.NewGuid(),
            OwnerMemberId = memberId,
            CreatedAtUtc = now,
            UpdatedAtUtc = now
        };
        Apply(business, normalized);
        db.Businesses.Add(business);
        db.BusinessChanges.Add(NewChange(business, memberId, now, "Created"));
        return business;
    }

    private bool TryUpdateBusiness(Business business, Guid memberId, NormalizedBusiness normalized, DateTimeOffset now)
    {
        List<string> changed = BusinessProfileValidator.DescribeChanges(business, normalized);
        if (changed.Count == 0)
            return false;

        Apply(business, normalized);
        business.UpdatedAtUtc = now;
        db.BusinessChanges.Add(NewChange(business, memberId, now, string.Join(", ", changed)));
        return true;
    }

    private async Task<bool> HasBusinessRoleAsync(Guid memberId, CancellationToken cancellationToken) =>
        (await GetHeldRolesAsync(memberId, cancellationToken)).Roles
            .Any(role => role is CommerceRole.Wholesaler or CommerceRole.Retailer);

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

    private static CommerceProfileSnapshot ToSnapshot(Guid memberId, HeldRoles roles, Business? business)
    {
        CommerceRole[] roleList = [.. roles.Roles];
        return new CommerceProfileSnapshot(
            memberId,
            roleList,
            roles.DefaultRole,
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
}
