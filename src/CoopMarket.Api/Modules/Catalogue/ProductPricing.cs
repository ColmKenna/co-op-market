using CoopMarket.Api.Modules.Catalogue.Data;
using CoopMarket.Api.Modules.Commerce.Data;

namespace CoopMarket.Api.Modules.Catalogue;

internal sealed record TierInput(CommerceRole? Role, int Quantity, decimal Price);

internal sealed record PriceInput(
    string Version, decimal UnitPrice, decimal VatRate, decimal? SalePrice, DateOnly? SaleFrom,
    DateOnly? SaleUntil, TierInput[]? Tiers)
{
    internal string? Error(CommerceRole seller, bool noVat) =>
        ValidateBasePriceAndVat(noVat) ??
        ValidateSaleWindow() ??
        ValidateTiers(seller);

    private string? ValidateBasePriceAndVat(bool noVat)
    {
        if (!ValidPrice(UnitPrice))
            return "Enter a positive euro unit price with up to two decimal places.";
        if (VatRate is < 0 or > 100 || decimal.Round(VatRate, 2) != VatRate || (noVat && VatRate != 0))
            return noVat ? "A business without VAT registration cannot charge VAT." : "Check the VAT percentage.";
        return null;
    }

    private bool HasSaleFields() =>
        SalePrice is not null || SaleFrom is not null || SaleUntil is not null;

    private bool HasValidSaleDates() =>
        SaleFrom is not null && SaleUntil is not null && SaleUntil >= SaleFrom;

    private string? ValidateSaleWindow()
    {
        if (!HasSaleFields())
            return null;
        if (SalePrice is not { } sale || !ValidPrice(sale) || sale >= UnitPrice)
            return "Enter a positive sale price below the standard unit price.";
        return HasValidSaleDates()
            ? null
            : "Choose both sale dates with the end on or after the start.";
    }

    private string? ValidateTiers(CommerceRole seller)
    {
        if (Tiers is not { Length: > 0 })
            return null;
        if (seller != CommerceRole.Wholesaler)
            return "Only wholesalers can set volume or role prices.";
        if (Tiers.Length > 100 || Tiers.Any(IsInvalidTier))
            return "Use up to 100 rows with valid roles, positive quantities and positive euro prices.";
        foreach (var group in Tiers.GroupBy(t => t.Role))
            if (ValidateTierGroup(group.Key, group) is { } error)
                return error;
        return null;
    }

    private static bool IsInvalidTier(TierInput? tier) =>
        tier is null || !ValidPrice(tier.Price) || tier.Quantity < 1 ||
        (tier.Role is { } role && !Enum.IsDefined(role));

    private string? ValidateTierGroup(CommerceRole? role, IEnumerable<TierInput> group)
    {
        var rows = group.OrderBy(t => t.Quantity).ToArray();
        if (role is not null && rows[0].Quantity != 1)
            return "Start each role's prices at quantity 1.";
        (int previous, decimal lastPrice) = role is null ? (1, UnitPrice) : (0, decimal.MaxValue);
        foreach (var row in rows)
        {
            if (row.Quantity <= previous)
                return "Use each quantity once per price list. The standard price already covers quantity 1.";
            if (row.Price > lastPrice)
                return "The unit price cannot increase for larger quantities.";
            previous = row.Quantity;
            lastPrice = row.Price;
        }
        return null;
    }

    private static bool ValidPrice(decimal amount) =>
        amount is > 0 and <= 9999999999.99m && decimal.Round(amount, 2) == amount;
}

internal sealed record UnitBreak(int Quantity, decimal UnitPrice);
internal sealed record BuyerPrice(decimal UnitPrice, bool Sale, string VatLabel, UnitBreak[] Tiers);

internal static class ProductPricing
{
    // Only the result may leave the API on a buyer-facing surface.
    public static BuyerPrice Quote(Product product, CommerceRole role, int quantity, bool noVat, DateOnly today)
    {
        if (product.UnitPrice is not { } standard)
            throw new InvalidOperationException("Set a unit price before quoting a product.");
        ArgumentOutOfRangeException.ThrowIfLessThan(quantity, 1);

        bool gross = role == CommerceRole.Customer && !noVat;
        decimal? sale = product.SaleFrom <= today && product.SaleUntil >= today ? product.SalePrice : null;
        decimal Display(decimal amount) => gross
            ? decimal.Round(amount * (1 + product.VatRate / 100m), 2, MidpointRounding.AwayFromZero)
            : amount;
        decimal OnSale(decimal price) => sale is { } offer ? Math.Min(offer, price) : price;

        bool custom = product.Tiers.Any(t => t.Role == role);
        CommerceRole? schedule = custom ? role : null;
        List<UnitBreak> rows = custom ? [] : [new(1, standard)];
        rows.AddRange(product.Tiers.Where(t => t.Role == schedule).OrderBy(t => t.Quantity)
            .Select(t => new UnitBreak(t.Quantity, t.Price)));
        decimal price = rows.Last(t => t.Quantity <= quantity).UnitPrice;
        bool showTable = product.SellerRole == CommerceRole.Wholesaler &&
                         role is CommerceRole.Wholesaler or CommerceRole.Retailer;
        return new BuyerPrice(Display(OnSale(price)), sale < price,
            noVat ? "No VAT" : gross ? "Includes VAT" : "Excludes VAT",
            showTable ? rows.Select(t => new UnitBreak(t.Quantity, Display(OnSale(t.UnitPrice)))).ToArray() : []);
    }
}
