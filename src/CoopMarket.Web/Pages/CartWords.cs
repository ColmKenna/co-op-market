using CoopMarket.Web.Services;
using Microsoft.AspNetCore.Mvc.ViewFeatures;

namespace CoopMarket.Web.Pages;

/// <summary>Tells the buyer on their cart what came of copying products into it.</summary>
public static class CartWords
{
    /// <summary>The names travel in a cookie, so there can't be many.</summary>
    private const int NameLimit = 10;

    public static void Tell(this ITempDataDictionary tempData, CartCopyDto copy)
    {
        if (copy.Count > 0)
            tempData["CartStatus"] = "The products are in your cart, at today's prices.";
        if (Describe(copy) is { } changes)
            tempData["CartChanges"] = changes;
    }

    /// <returns>Null when everything was copied as it was.</returns>
    public static string? Describe(CartCopyDto copy)
    {
        List<string> parts = [];
        if (copy.LeftOut.Length > 0)
            parts.Add($"{(copy.Count == 0 ? "Nothing was copied. " : "")}You can't buy now: {List(copy.LeftOut)}.");
        if (copy.Changed.Length > 0)
            parts.Add($"Quantities changed to what you can buy: {List([.. copy.Changed.Select(change => $"{change.Name} ({change.Quantity} instead of {change.Wanted})")])}.");
        return parts.Count == 0 ? null : string.Join("\n", parts);
    }

    private static string List(string[] names) =>
        string.Join(", ", names.Take(NameLimit)) + (names.Length > NameLimit ? $" and {names.Length - NameLimit} more" : "");
}
