using System.Text.Json.Serialization;
using CoopMarket.Api.Modules.Catalogue;
using CoopMarket.Api.Modules.Commerce;
using CoopMarket.Api.Modules.Commerce.Data;
using CoopMarket.Api.Modules.Ordering.Data;
using Microsoft.EntityFrameworkCore;

namespace CoopMarket.Api.Modules.Ordering;

/// <summary>What stands in the way of buying a line. The buyer sees it on the line itself.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<CartProblem>))]
internal enum CartProblem
{
    /// <summary>The product isn't for sale any more. Not counted.</summary>
    Withdrawn,

    /// <summary>Nothing is left. Not counted.</summary>
    SoldOut,

    /// <summary>Less is left than the buyer wants.</summary>
    ShortStock,

    /// <summary>The seller raised the minimum after the buyer added it.</summary>
    BelowMinimum
}

/// <param name="PriceSeen">The price that the buyer last saw, if it is different now.</param>
/// <param name="Left">How many are left, if that is fewer than the buyer wants.</param>
/// <param name="IsFinalSale">Whether private customers can't change their mind about it.</param>
internal sealed record CartLineView(
    Guid ProductId, string Name, string Unit, Guid? ImageId, int Quantity, int? MinimumOrderQuantity,
    decimal? UnitPrice, string? VatLabel, decimal? PriceSeen, decimal? Total, CartProblem? Problem, int? Left,
    bool IsFinalSale = false);

/// <param name="Name">Null when the seller doesn't trade any more, or not with this buyer.</param>
/// <param name="IsOnHold">Whether the seller stopped this buyer from placing new orders.</param>
internal sealed record CartSellerView(
    Guid BusinessId, string? Name, CommerceRole? Role, string? ContactEmail, PaymentTerm? Term, bool IsOnHold, CartLineView[] Lines, decimal Subtotal);

/// <param name="IsExpired">Whether the buyer has to reopen or copy it before they can order.</param>
/// <param name="CanReopen">Whether an expired cart can be reopened. Otherwise it can only be copied.</param>
internal sealed record CartView(
    CartSellerView[] Sellers, decimal Total, DateTimeOffset? ChangedAtUtc = null, bool IsExpired = false, bool CanReopen = false);

/// <param name="Wanted">How many there were.</param>
/// <param name="Quantity">How many are in the cart now, because of the stock or the minimum order.</param>
internal sealed record ChangedCopy(string Name, int Wanted, int Quantity);

/// <summary>What came of copying products into the cart.</summary>
/// <param name="Count">How many products were copied.</param>
/// <param name="LeftOut">The products that can't be bought now.</param>
internal sealed record CartCopy(int Count, string[] LeftOut, ChangedCopy[] Changed);

/// <param name="Known">The sellers that trade with this buyer.</param>
internal sealed record CartContents(
    CartSellerView[] Sellers, Dictionary<Guid, VisibleSeller> Known, Dictionary<Guid, TradeTerms> Terms);

internal sealed class Carts(OrderingDbContext db, ICatalogueDirectory catalogue, ICommerceDirectory commerce, BuyerAccounts accounts,
    TimeProvider clock)
{
    private const int Attempts = 3;

    public Task<int> CountAsync(Guid memberId, CommerceRole role, CancellationToken token) =>
        ActiveLines(memberId, role).CountAsync(token);

    /// <returns>What is in the cart, or nothing once it expired.</returns>
    public IQueryable<CartLine> ActiveLines(Guid memberId, CommerceRole role)
    {
        DateTimeOffset expired = clock.GetUtcNow().AddDays(-Cart.DaysToExpire);
        return db.CartLines.Where(line => db.Carts.Any(cart =>
            cart.Id == line.CartId && cart.MemberId == memberId && cart.Role == role && cart.ChangedAtUtc > expired));
    }

    public async Task<CartView> ShowAsync(Guid memberId, CommerceRole role, CancellationToken token)
    {
        Cart? cart = await db.Carts.AsNoTracking().Include(own => own.Lines)
            .SingleOrDefaultAsync(own => own.MemberId == memberId && own.Role == role, token);
        if (cart is null || cart.Lines.Count == 0)
            return new CartView([], 0);
        CartLine[] lines = [.. cart.Lines.OrderBy(line => line.AddedAtUtc).ThenBy(line => line.ProductId)];

        Dictionary<Guid, ProductOffer> offers = await catalogue.FindOffersAsync(
            lines.ToDictionary(line => line.ProductId, line => line.Quantity), memberId, role, token);
        CartSellerView[] groups = (await DescribeAsync(lines, offers, memberId, role, token)).Sellers;
        return new CartView(
            groups, groups.Sum(group => group.Subtotal), cart.ChangedAtUtc, IsOlderThan(cart, Cart.DaysToExpire), CanReopen(cart));
    }

    /// <summary>Describes the lines by seller, in the order that they were added.</summary>
    public async Task<CartContents> DescribeAsync(
        CartLine[] lines, Dictionary<Guid, ProductOffer> offers, Guid memberId, CommerceRole role, CancellationToken token)
    {
        Dictionary<Guid, VisibleSeller> sellers = offers.Values.Select(offer => offer.Seller)
            .DistinctBy(seller => seller.Id).ToDictionary(seller => seller.Id);
        Guid[] others = [.. lines.Select(line => line.BusinessId).Distinct().Where(id => !sellers.ContainsKey(id))];
        if (others.Length > 0)
        {
            foreach (VisibleSeller seller in await catalogue.FindSellersAsync(others, memberId, token))
                sellers.TryAdd(seller.Id, seller);
        }

        Dictionary<Guid, TradeTerms> terms = await accounts.FindTermsAsync([.. sellers.Keys], memberId, role, token);
        CartSellerView[] groups =
        [
            .. lines.GroupBy(line => line.BusinessId).Select(group =>
            {
                CartLineView[] views = [.. group.Select(line => Describe(line, offers.GetValueOrDefault(line.ProductId)))];
                VisibleSeller? seller = sellers.GetValueOrDefault(group.Key);
                TradeTerms? agreed = terms.GetValueOrDefault(group.Key);
                return new CartSellerView(
                    group.Key, seller?.Name, seller?.Role, seller?.ContactEmail, agreed?.Term,
                    agreed?.Status == BuyerStatus.OnHold, views, views.Sum(view => view.Total ?? 0));
            })
        ];
        return new CartContents(groups, sellers, terms);
    }

    /// <summary>Makes an expired cart active again, with everything that is in it. The cart shows what changed meanwhile.</summary>
    /// <returns>False when it expired too long ago.</returns>
    public Task<bool> ReopenAsync(Guid memberId, CommerceRole role, CancellationToken token) =>
        ChangeAsync(async () =>
        {
            // Perhaps it was reopened in another tab.
            if (await FindAsync(memberId, role, token) is not { } cart || !IsOlderThan(cart, Cart.DaysToExpire))
                return true;
            if (!CanReopen(cart))
                return false;
            cart.ChangedAtUtc = clock.GetUtcNow();
            await db.SaveChangesAsync(token);
            return true;
        });

    /// <summary>
    ///     Takes out what can't be bought, and changes quantities to what can. The buyer looks at the cart again before they
    ///     order. A cart that is too old to reopen is made active this way too.
    /// </summary>
    public Task<CartCopy> RepairAsync(Guid memberId, CommerceRole role, CancellationToken token) =>
        ChangeAsync(async () =>
        {
            Cart? cart = await FindAsync(memberId, role, token);
            if (cart is null)
                return new CartCopy(0, [], []);

            Dictionary<Guid, ProductOffer> offers = await catalogue.FindOffersAsync(
                cart.Lines.ToDictionary(line => line.ProductId, line => line.Quantity), memberId, role, token);
            List<string> leftOut = [];
            List<ChangedCopy> changed = [];
            foreach (CartLine line in cart.Lines.OrderBy(line => line.AddedAtUtc).ThenBy(line => line.ProductId).ToArray())
            {
                if (Fit(offers.GetValueOrDefault(line.ProductId), line.Quantity) is not { } quantity)
                {
                    leftOut.Add(line.Name);
                    db.CartLines.Remove(line);
                    continue;
                }

                if (quantity != line.Quantity)
                    changed.Add(new ChangedCopy(line.Name, line.Quantity, quantity));
                line.Quantity = quantity;
            }

            cart.ChangedAtUtc = clock.GetUtcNow();
            await db.SaveChangesAsync(token);
            return new CartCopy(cart.Lines.Count, [.. leftOut], [.. changed]);
        });

    /// <summary>
    ///     Adds what the member ordered before to their cart, as far as it can be bought now, at the prices of now. Doing it
    ///     twice changes nothing, because a product that is there already isn't added on top.
    /// </summary>
    /// <returns>Null when the member has no such order.</returns>
    public async Task<CartCopy?> CopyOrderAsync(Guid memberId, CommerceRole role, Guid orderId, CancellationToken token)
    {
        OrderLine[] ordered = await db.Orders.AsNoTracking().Where(order => order.Id == orderId && order.BuyerId == memberId)
            .SelectMany(order => order.Lines).OrderBy(line => line.Position).ToArrayAsync(token);
        if (ordered.Length == 0)
            return null;
        return await ChangeAsync(async () =>
        {
            DateTimeOffset now = clock.GetUtcNow();
            Cart? cart = await FindAsync(memberId, role, token);
            if (cart is null)
            {
                cart = new Cart { Id = Guid.NewGuid(), MemberId = memberId, Role = role };
                db.Carts.Add(cart);
            }

            Dictionary<Guid, CartLine> lines = cart.Lines.ToDictionary(line => line.ProductId);
            // A price can depend on the quantity.
            Dictionary<Guid, int> wanted = ordered.ToDictionary(
                line => line.ProductId, line => Math.Max(line.Quantity, lines.GetValueOrDefault(line.ProductId)?.Quantity ?? 0));
            Dictionary<Guid, ProductOffer> offers = await catalogue.FindOffersAsync(wanted, memberId, role, token);
            List<string> leftOut = [];
            List<ChangedCopy> changed = [];
            foreach (OrderLine source in ordered)
            {
                ProductOffer? offer = offers.GetValueOrDefault(source.ProductId);
                lines.TryGetValue(source.ProductId, out CartLine? line);
                if (Fit(offer, wanted[source.ProductId]) is not { } quantity ||
                    (role == CommerceRole.Customer && offer!.Seller.Phone is null) ||
                    (line is null && cart.Lines.Count >= Cart.LineLimit))
                {
                    leftOut.Add(source.Name);
                    continue;
                }

                if (quantity != wanted[source.ProductId])
                    changed.Add(new ChangedCopy(source.Name, wanted[source.ProductId], quantity));
                if (line is null)
                {
                    line = new CartLine
                    {
                        CartId = cart.Id, ProductId = source.ProductId, BusinessId = offer!.Seller.Id, Name = offer.Name,
                        // Keeps the order of the lines.
                        Unit = offer.Unit, AddedAtUtc = now.AddTicks(source.Position)
                    };
                    db.CartLines.Add(line);
                }

                line.Quantity = quantity;
                line.PriceSeen = offer!.Price.UnitPrice;
            }

            int count = ordered.Length - leftOut.Count;
            if (count > 0)
            {
                cart.ChangedAtUtc = now;
                await db.SaveChangesAsync(token);
            }

            return new CartCopy(count, [.. leftOut], [.. changed]);
        });
    }

    /// <returns>How many of these can be bought now, or null for none.</returns>
    private static int? Fit(ProductOffer? offer, int quantity) =>
        offer is null || offer.Sellable < offer.MinimumOrderQuantity
            ? null
            : Math.Clamp(quantity, offer.MinimumOrderQuantity, offer.Sellable);

    private bool CanReopen(Cart cart) =>
        IsOlderThan(cart, Cart.DaysToExpire) && !IsOlderThan(cart, Cart.DaysToExpire + Cart.DaysToReopen);

    private bool IsOlderThan(Cart cart, int days) => cart.ChangedAtUtc <= clock.GetUtcNow().AddDays(-days);

    /// <summary>Puts a product in the cart. If it is there already, the quantity is added to what is there.</summary>
    /// <returns>What to correct, or null when it was done.</returns>
    public Task<string?> AddAsync(Guid memberId, CommerceRole role, Guid productId, int quantity, CancellationToken token) =>
        ChangeAsync<string?>(async () =>
        {
            DateTimeOffset now = clock.GetUtcNow();
            Cart? cart = await FindAsync(memberId, role, token);
            CartLine? line = cart?.Lines.SingleOrDefault(existing => existing.ProductId == productId);
            long wanted = (long)quantity + (line?.Quantity ?? 0);
            (ProductOffer? offer, string? error) = await CheckAsync(memberId, role, productId, quantity, wanted, token);
            if (offer is null)
                return error;
            if (await commerce.FindBusinessAsync(memberId, token) is { } business && business.Id == offer.Seller.Id)
                return "This is your own product, so you can't buy it.";
            if (role == CommerceRole.Customer && offer.Seller.Phone is null)
                return "This seller doesn't take orders from private customers yet.";

            if (cart is null)
            {
                cart = new Cart { Id = Guid.NewGuid(), MemberId = memberId, Role = role };
                db.Carts.Add(cart);
            }

            if (line is null)
            {
                if (cart.Lines.Count >= Cart.LineLimit)
                    return $"Your cart already has {Cart.LineLimit} products. Remove one to add another.";

                line = new CartLine
                {
                    CartId = cart.Id, ProductId = productId, BusinessId = offer.Seller.Id, Name = offer.Name, Unit = offer.Unit,
                    AddedAtUtc = now
                };
                db.CartLines.Add(line);
            }

            line.Quantity = (int)wanted;
            line.PriceSeen = offer.Price.UnitPrice;
            cart.ChangedAtUtc = now;
            await db.SaveChangesAsync(token);
            return null;
        });

    /// <returns>What to correct, or null when it was done.</returns>
    public Task<string?> SetQuantityAsync(
        Guid memberId, CommerceRole role, Guid productId, int quantity, CancellationToken token) =>
        ChangeAsync<string?>(async () =>
        {
            Cart? cart = await FindAsync(memberId, role, token);
            if (cart?.Lines.SingleOrDefault(existing => existing.ProductId == productId) is not { } line)
                return "This product isn't in your cart any more.";
            (ProductOffer? offer, string? error) = await CheckAsync(memberId, role, productId, quantity, quantity, token);
            if (offer is null)
                return error;

            line.Quantity = quantity;
            line.PriceSeen = offer.Price.UnitPrice;
            cart.ChangedAtUtc = clock.GetUtcNow();
            await db.SaveChangesAsync(token);
            return null;
        });

    public Task RemoveAsync(Guid memberId, CommerceRole role, Guid productId, CancellationToken token) =>
        ChangeAsync<string?>(async () =>
        {
            Cart? cart = await FindAsync(memberId, role, token);
            if (cart?.Lines.SingleOrDefault(existing => existing.ProductId == productId) is { } line)
            {
                db.CartLines.Remove(line);
                cart.ChangedAtUtc = clock.GetUtcNow();
                await db.SaveChangesAsync(token);
            }

            return null;
        });

    private static CartLineView Describe(CartLine line, ProductOffer? offer)
    {
        if (offer is null)
            return new CartLineView(
                line.ProductId, line.Name, line.Unit, null, line.Quantity, null, null, null, null, null, CartProblem.Withdrawn, null);

        CartProblem? problem = offer.Sellable == 0 ? CartProblem.SoldOut
            : line.Quantity > offer.Sellable ? CartProblem.ShortStock
            : line.Quantity < offer.MinimumOrderQuantity ? CartProblem.BelowMinimum
            : null;
        decimal price = offer.Price.UnitPrice;
        return new CartLineView(
            line.ProductId, offer.Name, offer.Unit, offer.ImageId, line.Quantity, offer.MinimumOrderQuantity,
            price, offer.Price.VatLabel, line.PriceSeen == price ? null : line.PriceSeen,
            problem == CartProblem.SoldOut ? null : price * line.Quantity, problem,
            problem == CartProblem.ShortStock ? offer.Sellable : null, offer.IsFinalSale);
    }

    /// <param name="entered">What the buyer typed, which the seller's minimum applies to.</param>
    /// <param name="wanted">How many there would be in the cart.</param>
    private async Task<(ProductOffer? Offer, string? Error)> CheckAsync(
        Guid memberId, CommerceRole role, Guid productId, int entered, long wanted, CancellationToken token)
    {
        if (entered < 1)
            return (null, "Enter a whole quantity of at least 1.");

        int quantity = (int)Math.Min(wanted, int.MaxValue);
        if (!(await catalogue.FindOffersAsync(new Dictionary<Guid, int> { [productId] = quantity }, memberId, role, token))
                .TryGetValue(productId, out ProductOffer? offer))
            return (null, "This product isn't for sale any more.");
        if (offer.Sellable == 0)
            return (null, "This product is out of stock.");
        if (entered < offer.MinimumOrderQuantity)
            return (null, $"The minimum order is {offer.MinimumOrderQuantity}.");
        return wanted > offer.Sellable
            ? (null, wanted == entered
                ? $"Only {offer.Sellable} left. Enter a smaller quantity."
                : $"Only {offer.Sellable} left, and you already have {wanted - entered} in your cart.")
            : (offer, null);
    }

    private Task<Cart?> FindAsync(Guid memberId, CommerceRole role, CancellationToken token) =>
        db.Carts.Include(cart => cart.Lines)
            .SingleOrDefaultAsync(cart => cart.MemberId == memberId && cart.Role == role, token);

    /// <summary>Starts again from what is saved now when the member changed the same cart in another tab.</summary>
    private async Task<T> ChangeAsync<T>(Func<Task<T>> change)
    {
        for (int attempt = 1;; attempt++)
        {
            try
            {
                return await change();
            }
            catch (DbUpdateException error) when (attempt < Attempts &&
                                                  (error is DbUpdateConcurrencyException || SqlErrorChecks.IsDuplicateKey(error)))
            {
                db.ChangeTracker.Clear();
            }
        }
    }
}
