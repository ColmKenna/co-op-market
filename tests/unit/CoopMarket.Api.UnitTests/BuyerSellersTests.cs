using CoopMarket.Api.Modules.Catalogue;
using CoopMarket.Api.Modules.Commerce;
using CoopMarket.Api.Modules.Commerce.Data;
using CoopMarket.Api.Modules.Ordering;

namespace CoopMarket.Api.UnitTests;

public sealed class BuyerSellersTests
{
    private static readonly DateTimeOffset Joined = new(2026, 1, 15, 9, 0, 0, TimeSpan.Zero);

    [Fact]
    public async Task Should_ExcludeBlockedSellersAndKeepVisibleOnes_When_FindAsyncCalled()
    {
        Guid allowedId = Guid.NewGuid();
        Guid blockedId = Guid.NewGuid();
        Guid buyerId = Guid.NewGuid();
        VisibleSeller allowed = CreateSeller(allowedId, CommerceRole.Wholesaler, "Green Farm");
        VisibleSeller blocked = CreateSeller(blockedId, CommerceRole.Retailer, "Blocked Shop");
        FakeCommerceDirectory commerce = new([allowed, blocked]);
        FakeBuyerAccounts accounts = new([blockedId]);
        BuyerSellers sut = new(commerce, accounts);

        List<VisibleSeller> result = await sut.FindAsync([allowedId, blockedId], buyerId, CancellationToken.None);

        VisibleSeller only = Assert.Single(result);
        Assert.Equal(allowedId, only.Id);
        Assert.Equal("Green Farm", only.Name);
        Assert.NotNull(commerce.RequestedBusinessIds);
        Assert.Equal([allowedId, blockedId], commerce.RequestedBusinessIds);
        Assert.Equal(buyerId, accounts.RequestedBuyerId);
    }

    [Fact]
    public async Task Should_ExcludeAllRolesForBlockedBusiness_When_BusinessTradesUnderMultipleRoles()
    {
        Guid blockedId = Guid.NewGuid();
        Guid allowedId = Guid.NewGuid();
        VisibleSeller blockedWholesale = CreateSeller(blockedId, CommerceRole.Wholesaler, "Dual Co");
        VisibleSeller blockedRetail = CreateSeller(blockedId, CommerceRole.Retailer, "Dual Co");
        VisibleSeller allowedRetail = CreateSeller(allowedId, CommerceRole.Retailer, "Open Shop");
        BuyerSellers sut = new(
            new FakeCommerceDirectory([blockedWholesale, blockedRetail, allowedRetail]),
            new FakeBuyerAccounts([blockedId]));

        List<VisibleSeller> result = await sut.FindAsync([blockedId, allowedId], Guid.NewGuid(), CancellationToken.None);

        VisibleSeller only = Assert.Single(result);
        Assert.Equal(allowedId, only.Id);
        Assert.Equal(CommerceRole.Retailer, only.Role);
    }

    [Fact]
    public async Task Should_ReturnAllVisibleSellers_When_NoSellersBlockBuyer()
    {
        Guid firstId = Guid.NewGuid();
        Guid secondId = Guid.NewGuid();
        VisibleSeller first = CreateSeller(firstId, CommerceRole.Wholesaler, "First");
        VisibleSeller second = CreateSeller(secondId, CommerceRole.Retailer, "Second");
        BuyerSellers sut = new(
            new FakeCommerceDirectory([first, second]),
            new FakeBuyerAccounts([]));

        List<VisibleSeller> result = await sut.FindAsync([firstId, secondId], Guid.NewGuid(), CancellationToken.None);

        Assert.Equal([firstId, secondId], result.Select(s => s.Id));
    }

    [Fact]
    public async Task Should_ReturnEmptyList_When_NoVisibleSellersExist()
    {
        BuyerSellers sut = new(
            new FakeCommerceDirectory([]),
            new FakeBuyerAccounts([Guid.NewGuid()]));

        List<VisibleSeller> result = await sut.FindAsync([], Guid.NewGuid(), CancellationToken.None);

        Assert.Empty(result);
    }

    [Fact]
    public async Task Should_ForwardCancellationTokenToBothDependencies_When_FindAsyncCalled()
    {
        using CancellationTokenSource cts = new();
        FakeCommerceDirectory commerce = new([]);
        FakeBuyerAccounts accounts = new([]);
        BuyerSellers sut = new(commerce, accounts);

        await sut.FindAsync([Guid.NewGuid()], Guid.NewGuid(), cts.Token);

        Assert.Equal(cts.Token, commerce.ReceivedToken);
        Assert.Equal(cts.Token, accounts.ReceivedToken);
    }

    private static VisibleSeller CreateSeller(Guid id, CommerceRole role, string name) =>
        new(id, role, name, "hello@example.ie", false, "IE1234567T", "1 Main St", null, "Cork", null, Joined, null);

    private sealed class FakeCommerceDirectory(List<VisibleSeller> visible) : ICommerceDirectory
    {
        public Guid[]? RequestedBusinessIds { get; private set; }
        public CancellationToken ReceivedToken { get; private set; }

        public Task<List<VisibleSeller>> VisibleSellersAsync(Guid[] businessIds, CancellationToken token)
        {
            RequestedBusinessIds = businessIds;
            ReceivedToken = token;
            return Task.FromResult(visible);
        }

        public Task<HeldRoles> GetHeldRolesAsync(Guid memberId, CancellationToken cancellationToken) =>
            throw new NotImplementedException();
        public Task<Dictionary<Guid, Guid>> FindOwnersAsync(Guid[] businessIds, CancellationToken token) =>
            throw new NotImplementedException();
        public Task<SellerBusiness?> FindBusinessAsync(Guid memberId, CancellationToken token) =>
            throw new NotImplementedException();
        public Task<SellerBusiness?> FindRepresentedAsync(Guid businessId, Guid salespersonId, CancellationToken token) =>
            throw new InvalidOperationException("Unexpected lookup of a represented business.");
        public Task<SellerBusiness> EnsureBusinessAsync(Guid memberId, CancellationToken token) =>
            throw new NotImplementedException();
        public Task SetHiddenAsync(Guid memberId, bool isHidden, CancellationToken cancellationToken) =>
            throw new NotImplementedException();
        public Task EraseAsync(Guid memberId, CancellationToken cancellationToken) =>
            throw new NotImplementedException();
    }

    private sealed class FakeBuyerAccounts(HashSet<Guid> blocking) : IBuyerAccounts
    {
        public Guid? RequestedBuyerId { get; private set; }
        public CancellationToken ReceivedToken { get; private set; }

        public Task<HashSet<Guid>> FindSellersBlockingAsync(Guid buyerId, CancellationToken token)
        {
            RequestedBuyerId = buyerId;
            ReceivedToken = token;
            return Task.FromResult(blocking);
        }

        public Task<HashSet<(Guid BusinessId, Guid BuyerId)>> FindBlockedAsync(
            Guid[] businessIds, Guid[] buyerIds, CancellationToken token) =>
            throw new NotImplementedException();
    }
}
