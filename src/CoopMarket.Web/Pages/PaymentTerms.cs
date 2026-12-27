using CoopMarket.Web.Services;
using Microsoft.AspNetCore.Mvc.Rendering;

namespace CoopMarket.Web.Pages;

/// <summary>The words for payment terms.</summary>
public static class PaymentTerms
{
    public static string Describe(PaymentTerm term) => term switch
    {
        PaymentTerm.DueOnReceipt => "Due on receipt",
        PaymentTerm.Net7 => "Within 7 days",
        PaymentTerm.Net14 => "Within 14 days",
        PaymentTerm.Net30 => "Within 30 days",
        PaymentTerm.Net60 => "Within 60 days",
        _ => throw new ArgumentOutOfRangeException(nameof(term), term, null)
    };

    public static IEnumerable<SelectListItem> Options { get; } =
        [.. Enum.GetValues<PaymentTerm>().Select(term => new SelectListItem(Describe(term), term.ToString()))];

    public static string Describe(BuyerStatus status) => status switch
    {
        BuyerStatus.Active => "Active",
        BuyerStatus.OnHold => "On hold",
        BuyerStatus.Blocked => "Blocked",
        _ => throw new ArgumentOutOfRangeException(nameof(status), status, null)
    };
}
