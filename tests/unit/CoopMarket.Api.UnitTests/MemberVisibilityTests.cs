using CoopMarket.Api.Modules.Commerce;
using CoopMarket.Api.Modules.Members;
using CoopMarket.Api.Modules.Sharing;

namespace CoopMarket.Api.UnitTests;

public sealed class MemberVisibilityTests
{
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Should_UpdateListingsThenCommerceWithSameHiddenFlag_When_SetHiddenAsyncCalled(bool isHidden)
    {
        List<string> callOrder = [];
        FakeListingDirectory listings = new(callOrder);
        FakeProjectDirectory projects = new(callOrder);
        FakeCommerceDirectory commerce = new(callOrder);
        MemberVisibility visibility = new(listings, projects, commerce);
        Guid memberId = Guid.NewGuid();
        using CancellationTokenSource cts = new();

        await visibility.SetHiddenAsync(memberId, isHidden, cts.Token);

        Assert.Equal(["listings", "projects", "commerce"], callOrder);
        (Guid MemberId, bool IsHidden, CancellationToken Token) listingCall = Assert.Single(listings.SetHiddenCalls);
        Assert.Equal(memberId, listingCall.MemberId);
        Assert.Equal(isHidden, listingCall.IsHidden);
        Assert.Equal(cts.Token, listingCall.Token);

        (Guid MemberId, bool IsHidden, CancellationToken Token) commerceCall = Assert.Single(commerce.SetHiddenCalls);
        Assert.Equal(memberId, commerceCall.MemberId);
        Assert.Equal(isHidden, commerceCall.IsHidden);
        Assert.Equal(cts.Token, commerceCall.Token);
    }

    [Fact]
    public async Task Should_PropagateCancellationAndSkipCommerce_When_TokenIsCancelledDuringListingsUpdate()
    {
        List<string> callOrder = [];
        FakeListingDirectory listings = new(callOrder, honorCancellation: true);
        FakeProjectDirectory projects = new(callOrder);
        FakeCommerceDirectory commerce = new(callOrder);
        MemberVisibility visibility = new(listings, projects, commerce);
        using CancellationTokenSource cts = new();
        await cts.CancelAsync();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            visibility.SetHiddenAsync(Guid.NewGuid(), isHidden: true, cts.Token));

        Assert.Empty(commerce.SetHiddenCalls);
    }

    private sealed class FakeListingDirectory(List<string> callOrder, bool honorCancellation = false) : IListingDirectory
    {
        public List<(Guid MemberId, bool IsHidden, CancellationToken Token)> SetHiddenCalls { get; } = [];

        public Task SetHiddenAsync(Guid memberId, bool isHidden, CancellationToken cancellationToken)
        {
            if (honorCancellation)
                cancellationToken.ThrowIfCancellationRequested();

            callOrder.Add("listings");
            SetHiddenCalls.Add((memberId, isHidden, cancellationToken));
            return Task.CompletedTask;
        }

        public Task<ListingOffer?> FindAsync(Guid id, CancellationToken cancellationToken) =>
            throw new NotImplementedException();

        public Task<bool> ReserveAsync(Guid id, Guid exchangeId, CancellationToken cancellationToken) =>
            throw new NotImplementedException();

        public Task LendAsync(Guid id, Guid exchangeId, CancellationToken cancellationToken) =>
            throw new NotImplementedException();

        public Task CloseAsync(Guid id, CancellationToken cancellationToken) =>
            throw new NotImplementedException();

        public Task ReleaseAsync(Guid id, Guid exchangeId, CancellationToken cancellationToken) =>
            throw new NotImplementedException();

        public Task TakeDownAsync(Guid id, CancellationToken cancellationToken) =>
            throw new NotImplementedException();

        public Task EraseAsync(Guid memberId, CancellationToken cancellationToken) =>
            throw new NotImplementedException();
    }

    private sealed class FakeProjectDirectory(List<string> callOrder) : IProjectDirectory
    {
        public Task SetHiddenAsync(Guid memberId, bool isHidden, CancellationToken cancellationToken)
        {
            callOrder.Add("projects");
            return Task.CompletedTask;
        }

        public Task EraseAsync(Guid memberId, CancellationToken cancellationToken) =>
            throw new NotImplementedException();
    }

    private sealed class FakeCommerceDirectory(List<string> callOrder) : ICommerceDirectory
    {
        public List<(Guid MemberId, bool IsHidden, CancellationToken Token)> SetHiddenCalls { get; } = [];

        public Task SetHiddenAsync(Guid memberId, bool isHidden, CancellationToken cancellationToken)
        {
            callOrder.Add("commerce");
            SetHiddenCalls.Add((memberId, isHidden, cancellationToken));
            return Task.CompletedTask;
        }

        public Task<HeldRoles> GetHeldRolesAsync(Guid memberId, CancellationToken cancellationToken) =>
            throw new NotImplementedException();

        public Task<List<VisibleSeller>> VisibleSellersAsync(Guid[] businessIds, CancellationToken token) =>
            throw new NotImplementedException();

        public Task<Dictionary<Guid, Guid>> FindOwnersAsync(Guid[] businessIds, CancellationToken token) =>
            throw new NotImplementedException();

        public Task<SellerBusiness?> FindBusinessAsync(Guid memberId, CancellationToken token) =>
            throw new NotImplementedException();

        public Task<SellerBusiness?> FindRepresentedAsync(Guid businessId, Guid salespersonId, CancellationToken token) =>
            throw new InvalidOperationException("Unexpected lookup of a represented business.");
        public Task<SellerBusiness> EnsureBusinessAsync(Guid memberId, CancellationToken token) =>
            throw new NotImplementedException();

        public Task EraseAsync(Guid memberId, CancellationToken cancellationToken) =>
            throw new NotImplementedException();
    }
}
