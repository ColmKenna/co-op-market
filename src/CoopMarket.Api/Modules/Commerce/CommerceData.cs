using CoopMarket.Api.Modules.Commerce.Data;
using CoopMarket.Api.Modules.Members.DataExport;
using Microsoft.EntityFrameworkCore;

namespace CoopMarket.Api.Modules.Commerce;

internal sealed class CommerceData(CommerceDbContext db) : IMemberDataSource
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
                Complete = change.IsComplete
            }).ToArray())
        ];
    }
}
