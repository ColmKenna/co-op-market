namespace CoopMarket.Web.Services;

public sealed partial class CoopMarketApiClient
{
    public Task<ApiResult<CartDto>> GetCartAsync(CancellationToken token) =>
        SendAsync<CartDto>(ct => httpClient.GetAsync("/api/v1/cart", ct), token);

    public Task<ApiResult<CartCountDto>> CountCartAsync(CancellationToken token) =>
        SendAsync<CartCountDto>(ct => httpClient.GetAsync("/api/v1/cart/count", ct), token);

    public Task<ApiResult<Done>> AddToCartAsync(Guid productId, int quantity, CancellationToken token) =>
        SendAsync(ct => httpClient.PostAsJsonAsync($"/api/v1/cart/products/{productId}", new { quantity }, ct), Nothing, token);

    public Task<ApiResult<Done>> SetCartQuantityAsync(Guid productId, int quantity, CancellationToken token) =>
        SendAsync(ct => httpClient.PutAsJsonAsync($"/api/v1/cart/products/{productId}", new { quantity }, ct), Nothing, token);

    public Task<ApiResult<Done>> RemoveFromCartAsync(Guid productId, CancellationToken token) =>
        SendAsync(ct => httpClient.DeleteAsync($"/api/v1/cart/products/{productId}", ct), Nothing, token);

    /// <summary>Takes out what can't be bought, and changes quantities to what can.</summary>
    public Task<ApiResult<Done>> RepairCartAsync(CancellationToken token) =>
        SendAsync(ct => httpClient.PostAsync("/api/v1/cart/repair", null, ct), Nothing, token);

    public Task<ApiResult<CheckoutContactDto>> GetCheckoutContactAsync(CancellationToken token) =>
        SendAsync<CheckoutContactDto>(ct => httpClient.GetAsync("/api/v1/checkout/contact", ct), token);

    public Task<ApiResult<CheckoutReviewDto>> ReviewCheckoutAsync(string? county, Guid[] collectFrom, CancellationToken token) =>
        SendAsync<CheckoutReviewDto>(
            ct => httpClient.PostAsJsonAsync("/api/v1/checkout/review", new { county, collectFrom }, ct), token);

    /// <summary>Orders everything in the cart, or nothing. The answer is a conflict when something changed since the review.</summary>
    public Task<ApiResult<Done>> PlaceOrdersAsync(PlaceOrderInput input, CancellationToken token) =>
        SendAsync(ct => httpClient.PostAsJsonAsync("/api/v1/checkout", input, ct), Nothing, token);

    public Task<ApiResult<OrderSummaryDto[]>> GetPlacedOrdersAsync(Guid checkoutId, CancellationToken token) =>
        SendAsync<OrderSummaryDto[]>(ct => httpClient.GetAsync($"/api/v1/orders/checkouts/{checkoutId}", ct), token);

    public Task<ApiResult<OrderSummaryDto[]>> GetUnfinishedOrdersAsync(CancellationToken token) =>
        SendAsync<OrderSummaryDto[]>(ct => httpClient.GetAsync("/api/v1/orders/unfinished", ct), token);

    public Task<ApiResult<OrderDto>> GetOrderAsync(Guid id, CancellationToken token) =>
        SendAsync<OrderDto>(ct => httpClient.GetAsync($"/api/v1/orders/{id}", ct), token);

    public async Task<StreamedResponse> GetInvoiceAsync(Guid orderId, CancellationToken token)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, $"/api/v1/orders/{orderId}/invoice");
        return await StreamAsync(request, token);
    }

    public Task<ApiResult<CreditDto>> GetCreditAsync(int number, CancellationToken token) =>
        SendAsync<CreditDto>(ct => httpClient.GetAsync($"/api/v1/credit?number={number}", ct), token);

    public Task<ApiResult<Done>> SaveCreditAsync(
        PaymentTerm businessTerm, PaymentTerm privateTerm, decimal? creditLimit, string? paymentInstructions,
        CancellationToken token) =>
        SendAsync(
            ct => httpClient.PutAsJsonAsync(
                "/api/v1/credit", new { businessTerm, privateTerm, creditLimit, paymentInstructions }, ct), Nothing, token);

    public Task<ApiResult<BuyerDto>> GetBuyerAsync(Guid id, CancellationToken token) =>
        SendAsync<BuyerDto>(ct => httpClient.GetAsync($"/api/v1/credit/buyers/{id}", ct), token);

    public Task<ApiResult<Done>> SaveBuyerAsync(
        Guid id, PaymentTerm? term, LimitChoice limitChoice, decimal? creditLimit, BuyerStatus status, CancellationToken token) =>
        SendAsync(
            ct => httpClient.PutAsJsonAsync(
                $"/api/v1/credit/buyers/{id}", new { term, limitChoice, creditLimit, status }, ct), Nothing, token);
}
