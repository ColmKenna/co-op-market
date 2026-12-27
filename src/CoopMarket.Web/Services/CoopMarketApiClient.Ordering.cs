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

    public Task<ApiResult<CreditDto>> GetCreditAsync(int number, CancellationToken token) =>
        SendAsync<CreditDto>(ct => httpClient.GetAsync($"/api/v1/credit?number={number}", ct), token);

    public Task<ApiResult<Done>> SaveCreditAsync(
        PaymentTerm businessTerm, PaymentTerm privateTerm, decimal? creditLimit, CancellationToken token) =>
        SendAsync(
            ct => httpClient.PutAsJsonAsync("/api/v1/credit", new { businessTerm, privateTerm, creditLimit }, ct), Nothing, token);

    public Task<ApiResult<BuyerDto>> GetBuyerAsync(Guid id, CancellationToken token) =>
        SendAsync<BuyerDto>(ct => httpClient.GetAsync($"/api/v1/credit/buyers/{id}", ct), token);

    public Task<ApiResult<Done>> SaveBuyerAsync(
        Guid id, PaymentTerm? term, LimitChoice limitChoice, decimal? creditLimit, BuyerStatus status, CancellationToken token) =>
        SendAsync(
            ct => httpClient.PutAsJsonAsync(
                $"/api/v1/credit/buyers/{id}", new { term, limitChoice, creditLimit, status }, ct), Nothing, token);
}
