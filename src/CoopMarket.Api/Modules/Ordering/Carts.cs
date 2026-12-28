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

internal sealed record CartView(CartSellerView[] Sellers, decimal Total);

/// <param name="Known">The sellers that trade with this buyer.</param>
internal sealed record CartContents(
    CartSellerView[] Sellers, Dictionary<Guid, VisibleSeller> Known, Dictionary<Guid, TradeTerms> Terms);

internal sealed class Carts(OrderingDbContext db, ICatalogueDirectory catalogue, ICommerceDirectory commerce, BuyerAccounts accounts,
    TimeProvider clock)
{
    private const int Attempts = 3;

    public Task<int> CountAsync(Guid memberId, CommerceRole role, CancellationToken token) =>
        db.CartLines.CountAsync(
            line => db.Carts.Any(cart => cart.Id == line.CartId && cart.MemberId == memberId && cart.Role == role), token);

    public async Task<CartView> ShowAsync(Guid memberId, CommerceRole role, CancellationToken token)
    {
        CartLine[] lines = await db.CartLines.AsNoTracking()
            .Where(line => db.Carts.Any(cart => cart.Id == line.CartId && cart.MemberId == memberId && cart.Role == role))
            .OrderBy(line => line.AddedAtUtc).ThenBy(line => line.ProductId)
            .ToArrayAsync(token);
        if (lines.Length == 0)
            return new CartView([], 0);

        Dictionary<Guid, ProductOffer> offers = await catalogue.FindOffersAsync(
            lines.ToDictionary(line => line.ProductId, line => line.Quantity), memberId, role, token);
        CartSellerView[] groups = (await DescribeAsync(lines, offers, memberId, role, token)).Sellers;
        return new CartView(groups, groups.Sum(group => group.Subtotal));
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

    /// <summary>
    ///     Takes out what can't be bought, and changes quantities to what can. The buyer looks at the cart again before they
    ///     order.
    /// </summary>
    public Task RepairAsync(Guid memberId, CommerceRole role, CancellationToken token) =>
        ChangeAsync(async () =>
        {
            Cart? cart = await FindAsync(memberId, role, token);
            if (cart is null)
                return null;

            Dictionary<Guid, ProductOffer> offers = await catalogue.FindOffersAsync(
                cart.Lines.ToDictionary(line => line.ProductId, line => line.Quantity), memberId, role, token);
            foreach (CartLine line in cart.Lines.ToArray())
            {
                if (!offers.TryGetValue(line.ProductId, out ProductOffer? offer) || offer.Sellable < offer.MinimumOrderQuantity)
                    db.CartLines.Remove(line);
                else
                    line.Quantity = Math.Clamp(line.Quantity, offer.MinimumOrderQuantity, offer.Sellable);
            }

            cart.ChangedAtUtc = clock.GetUtcNow();
            await db.SaveChangesAsync(token);
            return null;
        });

    /// <summary>Puts a product in the cart. If it is there already, the quantity is added to what is there.</summary>
    /// <returns>What to correct, or null when it was done.</returns>
    public Task<string?> AddAsync(Guid memberId, CommerceRole role, Guid productId, int quantity, CancellationToken token) =>
        ChangeAsync(async () =>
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
        ChangeAsync(async () =>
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
        ChangeAsync(async () =>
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
    private async Task<string?> ChangeAsync(Func<Task<string?>> change)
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
