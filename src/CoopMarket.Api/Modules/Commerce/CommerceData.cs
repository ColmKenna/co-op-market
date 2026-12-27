using CoopMarket.Api.Modules.Commerce.Data;
using CoopMarket.Api.Modules.Members;
using CoopMarket.Api.Modules.Members.DataExport;
using Microsoft.EntityFrameworkCore;

namespace CoopMarket.Api.Modules.Commerce;

internal sealed class CommerceData(CommerceDbContext db, IMemberDirectory members) : IMemberDataSource
{
    public async Task<IReadOnlyList<ExportSection>> CollectAsync(ExportedMember member, CancellationToken cancellationToken)
    {
        List<MemberRole> roles = await db.MemberRoles.AsNoTracking()
            .Where(role => role.MemberId == member.Id)
            .OrderBy(role => role.Role)
            .ToListAsync(cancellationToken);
        Business? business = await db.Businesses.AsNoTracking()
            .SingleOrDefaultAsync(profile => profile.OwnerMemberId == member.Id, cancellationToken);
        List<BusinessChange> changes = business is null
            ? []
            : await db.BusinessChanges.AsNoTracking()
                .Where(change => change.BusinessId == business.Id)
                .OrderBy(change => change.ChangedAtUtc)
                .ToListAsync(cancellationToken);
        List<Affiliation> affiliations = await db.Affiliations.AsNoTracking()
            .Where(affiliation => affiliation.WholesalerMemberId == member.Id || affiliation.SalespersonMemberId == member.Id)
            .OrderBy(affiliation => affiliation.RequestedAtUtc)
            .ThenBy(affiliation => affiliation.Id)
            .ToListAsync(cancellationToken);
        Guid[] businessIds = [.. affiliations.Select(affiliation => affiliation.BusinessId).Distinct()];
        Dictionary<Guid, string> businessNames = businessIds.Length == 0
            ? []
            : await db.Businesses.AsNoTracking()
                .Where(profile => businessIds.Contains(profile.Id))
                .ToDictionaryAsync(profile => profile.Id, profile => profile.Name, cancellationToken);
        Guid[] otherMemberIds =
        [
            .. affiliations.Select(affiliation =>
                affiliation.WholesalerMemberId == member.Id ? affiliation.SalespersonMemberId : affiliation.WholesalerMemberId)
                .Distinct()
        ];
        Dictionary<Guid, string> otherNames = otherMemberIds.Length == 0
            ? []
            : await members.FindNamesAsync(otherMemberIds, cancellationToken);

        return
        [
            new ExportSection("marketplaceRoles", "Your marketplace roles", roles.Select(role => new
            {
                role.Role,
                role.IsDefault,
                AddedAt = role.AddedAtUtc
            }).ToArray()),
            new ExportSection("businessProfile", "Your business profile", business is null
                ? []
                : new object[]
                {
                    new
                    {
                        business.Name,
                        business.ContactEmail,
                        NotRegisteredForVat = business.IsNotVatRegistered,
                        business.VatNumber,
                        business.AddressLine1,
                        business.AddressLine2,
                        TownOrVillage = business.Place,
                        business.Postcode,
                        business.Phone,
                        Complete = business.IsComplete,
                        CreatedAt = business.CreatedAtUtc,
                        UpdatedAt = business.UpdatedAtUtc
                    }
                }),
            new ExportSection("businessProfileChanges", "Changes to your business profile", changes.Select(change => new
            {
                ChangedAt = change.ChangedAtUtc,
                change.ChangedFields,
                change.Name,
                change.ContactEmail,
                NotRegisteredForVat = change.IsNotVatRegistered,
                change.VatNumber,
                change.AddressLine1,
                change.AddressLine2,
                TownOrVillage = change.Place,
                change.Postcode,
                change.Phone,
                Complete = change.IsComplete
            }).ToArray()),
            new ExportSection("affiliations", "Your affiliations", affiliations.Select(affiliation =>
            {
                bool isWholesaler = affiliation.WholesalerMemberId == member.Id;
                Guid otherId = isWholesaler ? affiliation.SalespersonMemberId : affiliation.WholesalerMemberId;
                return new
                {
                    Role = isWholesaler ? "Wholesaler" : "Salesperson",
                    BusinessName = businessNames.GetValueOrDefault(affiliation.BusinessId) ?? "",
                    OtherMember = otherNames.GetValueOrDefault(otherId) ?? "A former member",
                    affiliation.Status,
                    affiliation.Note,
                    RequestedAt = affiliation.RequestedAtUtc,
                    DecidedAt = affiliation.DecidedAtUtc,
                    EndedAt = affiliation.EndedAtUtc
                };
            }).ToArray())
        ];
    }
}
