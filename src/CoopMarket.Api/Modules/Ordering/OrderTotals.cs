namespace CoopMarket.Api.Modules.Ordering;

/// <param name="Rate">In percent.</param>
/// <param name="Net">What the VAT is charged on.</param>
internal sealed record VatShare(decimal Rate, decimal Net, decimal Amount);

/// <summary>What one order costs, to the cent.</summary>
/// <param name="Goods">All lines together, with or without VAT like the prices.</param>
/// <param name="DeliveryFee">What the buyer pays for delivery, with VAT.</param>
/// <param name="Net">Goods and delivery without VAT.</param>
/// <param name="Vats">One for each rate. Empty when the seller isn't registered for VAT.</param>
internal sealed record OrderTotals(decimal Goods, decimal DeliveryFee, decimal Net, decimal Vat, decimal Total, VatShare[] Vats)
{
    /// <param name="lines">The price of each line, and its VAT rate, which is null when the seller isn't registered for VAT.</param>
    /// <param name="pricesIncludeVat">Whether those prices include VAT.</param>
    /// <param name="deliveryFee">What the buyer pays for delivery, with VAT.</param>
    public static OrderTotals Of(
        IEnumerable<(decimal Total, decimal? VatRate)> lines, bool pricesIncludeVat, decimal deliveryFee)
    {
        (decimal? Rate, decimal Goods)[] groups =
        [
            .. lines.GroupBy(line => line.VatRate).OrderBy(group => group.Key)
                .Select(group => (group.Key, group.Sum(line => line.Total)))
        ];
        decimal goods = groups.Sum(group => group.Goods);
        List<VatShare> vats = [];
        decimal total = 0, vat = 0, goodsSoFar = 0, feeSoFar = 0;
        foreach ((decimal? rate, decimal value) in groups)
        {
            decimal percent = rate ?? 0;
            decimal vatOnGoods = pricesIncludeVat ? VatWithin(value, percent) : Round(value * percent / 100);
            decimal withVat = pricesIncludeVat ? value : value + vatOnGoods;

            // Delivery is taxed like the goods, so it is divided between the rates by what the goods cost.
            // Rounding the running sum, and not each part, makes the parts add up to the fee.
            goodsSoFar += value;
            decimal fee = Round(deliveryFee * (goodsSoFar / goods)) - feeSoFar;
            feeSoFar += fee;

            decimal amount = vatOnGoods + VatWithin(fee, percent);
            total += withVat + fee;
            vat += amount;
            if (rate is not null)
                vats.Add(new VatShare(percent, withVat + fee - amount, amount));
        }

        return new OrderTotals(goods, deliveryFee, total - vat, vat, total, [.. vats]);
    }

    private static decimal VatWithin(decimal amount, decimal percent) => Round(amount * percent / (100 + percent));

    private static decimal Round(decimal amount) => decimal.Round(amount, 2, MidpointRounding.AwayFromZero);
}
