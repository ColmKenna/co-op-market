using CoopMarket.Api.Modules.Ordering.Data;

namespace CoopMarket.Api.Modules.Ordering;

/// <summary>Divides the amount of a credit note over the VAT rates of its invoice.</summary>
internal static class CreditShares
{
    /// <param name="invoiced">What the invoice charged for each rate.</param>
    /// <param name="credited">What earlier credit notes took back.</param>
    /// <param name="amount">With VAT, and no more than what is left of the invoice.</param>
    /// <returns>Shares that add up to the amount, and that never take back more of one rate than was charged.</returns>
    public static VatShare[] Divide(
        IEnumerable<VatShare> invoiced, IReadOnlyCollection<VatShare> credited, decimal amount)
    {
        VatShare[] left =
        [
            .. invoiced.OrderBy(vat => vat.Rate).Select(vat => new VatShare(
                vat.Rate,
                vat.Net - credited.Where(earlier => earlier.Rate == vat.Rate).Sum(earlier => earlier.Net),
                vat.Amount - credited.Where(earlier => earlier.Rate == vat.Rate).Sum(earlier => earlier.Amount)))
        ];
        decimal room = left.Sum(Gross);
        if (left.Length == 0)
            return [];
        ArgumentOutOfRangeException.ThrowIfGreaterThan(amount, room);

        decimal[] gross = [.. left.Select(vat => Math.Min(Gross(vat), Math.Floor(amount * Gross(vat) / room * 100) / 100))];
        // The cents that rounding down left over go where there is still room.
        decimal rest = amount - gross.Sum();
        for (int index = 0; index < left.Length && rest > 0; index++)
        {
            decimal extra = Math.Min(rest, Gross(left[index]) - gross[index]);
            gross[index] += extra;
            rest -= extra;
        }

        return [.. left.Zip(gross, Share).Where(share => Gross(share) > 0)];
    }

    public static VatShare[] Of(IEnumerable<OrderVat> vats) => [.. vats.Select(vat => new VatShare(vat.Rate, vat.Net, vat.Amount))];

    public static VatShare[] Of(IEnumerable<CreditNoteVat> vats) =>
        [.. vats.Select(vat => new VatShare(vat.Rate, vat.Net, vat.Amount))];

    private static decimal Gross(VatShare vat) => vat.Net + vat.Amount;

    private static VatShare Share(VatShare left, decimal gross)
    {
        // Taking back all that is left leaves no cent of VAT behind.
        decimal vat = gross == Gross(left)
            ? left.Amount
            : Math.Clamp(
                Math.Round(gross * left.Rate / (100 + left.Rate), 2, MidpointRounding.AwayFromZero),
                Math.Max(0, gross - left.Net), left.Amount);
        return new VatShare(left.Rate, gross - vat, vat);
    }
}
