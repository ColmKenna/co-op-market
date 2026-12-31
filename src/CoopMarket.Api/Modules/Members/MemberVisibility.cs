using CoopMarket.Api.Modules.Commerce;
using CoopMarket.Api.Modules.Sharing;

namespace CoopMarket.Api.Modules.Members;

/// <summary>Hides or restores a member's public presence across listings, projects, and commerce.</summary>
internal sealed class MemberVisibility(IListingDirectory listings, IProjectDirectory projects, ICommerceDirectory commerce)
{
    public async Task SetHiddenAsync(Guid memberId, bool isHidden, CancellationToken cancellationToken)
    {
        await listings.SetHiddenAsync(memberId, isHidden, cancellationToken);
        await projects.SetHiddenAsync(memberId, isHidden, cancellationToken);
        await commerce.SetHiddenAsync(memberId, isHidden, cancellationToken);
    }
}
