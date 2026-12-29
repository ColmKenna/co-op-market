using CoopMarket.Api.Auth;
using CoopMarket.Api.Modules.Commerce;
using CoopMarket.Api.Modules.Commerce.Data;
using CoopMarket.Api.Modules.Ordering.Data;

namespace CoopMarket.Api.Modules.Ordering;

internal sealed record CreditInput(PaymentTerm BusinessTerm, PaymentTerm PrivateTerm, decimal? CreditLimit, string? PaymentInstructions);

internal sealed record BuyerInput(PaymentTerm? Term, LimitChoice LimitChoice, decimal? CreditLimit, BuyerStatus Status);

/// <summary>Sellers set payment terms and credit limits here, for everyone and for one buyer.</summary>
internal static class CreditEndpoints
{
    public static void MapCreditEndpoints(this IEndpointRouteBuilder app)
    {
        RouteGroupBuilder group = app.MapGroup("/api/v1/credit")
            .RequireAuthorization(CoopMarketAuthPolicies.ApiScopePolicy)
            .RequireCommerceRole(CommerceRole.Wholesaler, CommerceRole.Retailer)
            .WithTags(OrderingModule.Name);
        group.MapGet("/", ShowAsync);
        group.MapPut("/", SaveAsync);
        group.MapGet("/buyers/{id:guid}", ShowBuyerAsync);
        group.MapPut("/buyers/{id:guid}", SaveBuyerAsync);
    }

    private static Task<IResult> ShowAsync(int? number, HttpContext context, SellerCredit credit, CancellationToken token) =>
        credit.ShowAsync(number, context, token);

    private static Task<IResult> SaveAsync(CreditInput input, HttpContext context, SellerCredit credit, CancellationToken token) =>
        credit.SaveAsync(input, context, token);

    private static Task<IResult> ShowBuyerAsync(Guid id, HttpContext context, SellerCredit credit, CancellationToken token) =>
        credit.ShowBuyerAsync(id, context, token);

    private static Task<IResult> SaveBuyerAsync(
        Guid id, BuyerInput input, HttpContext context, SellerCredit credit, CancellationToken token) =>
        credit.SaveBuyerAsync(id, input, context, token);
}
