using System.Globalization;

namespace CoopMarket.Web.Services;

public sealed partial class CoopMarketApiClient
{
    private async Task<ApiResult<T>> MutateCartAsync<T>(Task<ApiResult<T>> mutation) where T : class
    {
        try
        {
            return await mutation;
        }
        finally
        {
            // A timed-out request may have committed on the server.
            cartCount?.Invalidate();
        }
    }

    public Task<ApiResult<CartDto>> GetCartAsync(CancellationToken token) =>
        SendAsync<CartDto>(ct => httpClient.GetAsync("/api/v1/cart", ct), token);

    public Task<ApiResult<CartCountDto>> CountCartAsync(CancellationToken token) =>
        SendAsync<CartCountDto>(ct => httpClient.GetAsync("/api/v1/cart/count", ct), token);

    public Task<ApiResult<Done>> AddToCartAsync(Guid productId, int quantity, CancellationToken token) =>
        MutateCartAsync(SendAsync(ct => httpClient.PostAsJsonAsync($"/api/v1/cart/products/{productId}", new { quantity }, ct), Nothing, token));

    public Task<ApiResult<Done>> SetCartQuantityAsync(Guid productId, int quantity, CancellationToken token) =>
        MutateCartAsync(SendAsync(ct => httpClient.PutAsJsonAsync($"/api/v1/cart/products/{productId}", new { quantity }, ct), Nothing, token));

    public Task<ApiResult<Done>> RemoveFromCartAsync(Guid productId, CancellationToken token) =>
        MutateCartAsync(SendAsync(ct => httpClient.DeleteAsync($"/api/v1/cart/products/{productId}", ct), Nothing, token));

    /// <summary>Takes out what can't be bought, and changes quantities to what can.</summary>
    public Task<ApiResult<CartCopyDto>> RepairCartAsync(CancellationToken token) =>
        MutateCartAsync(SendAsync<CartCopyDto>(ct => httpClient.PostAsync("/api/v1/cart/repair", null, ct), token));

    /// <summary>Makes an expired cart active again. The answer is a conflict when it expired too long ago.</summary>
    public Task<ApiResult<Done>> ReopenCartAsync(CancellationToken token) =>
        MutateCartAsync(SendAsync(ct => httpClient.PostAsync("/api/v1/cart/reopening", null, ct), Nothing, token));

    /// <summary>Adds what the member ordered before to their cart, as far as it can be bought now.</summary>
    public Task<ApiResult<CartCopyDto>> CopyOrderToCartAsync(Guid orderId, CancellationToken token) =>
        MutateCartAsync(SendAsync<CartCopyDto>(ct => httpClient.PostAsync($"/api/v1/cart/orders/{orderId}", null, ct), token));

    public Task<ApiResult<CheckoutContactDto>> GetCheckoutContactAsync(CancellationToken token) =>
        SendAsync<CheckoutContactDto>(ct => httpClient.GetAsync("/api/v1/checkout/contact?includeReview=true", ct), token);

    public Task<ApiResult<CheckoutReviewDto>> ReviewCheckoutAsync(string? county, Guid[] collectFrom, CancellationToken token) =>
        SendAsync<CheckoutReviewDto>(
            ct => httpClient.PostAsJsonAsync("/api/v1/checkout/review", new { county, collectFrom }, ct), token);

    /// <summary>Orders everything in the cart, or nothing. The answer is a conflict when something changed since the review.</summary>
    public Task<ApiResult<Done>> PlaceOrdersAsync(PlaceOrderInput input, CancellationToken token) =>
        MutateCartAsync(SendAsync(ct => httpClient.PostAsJsonAsync("/api/v1/checkout", input, ct), Nothing, token));

    public Task<ApiResult<OrderSummaryDto[]>> GetPlacedOrdersAsync(Guid checkoutId, CancellationToken token) =>
        SendAsync<OrderSummaryDto[]>(ct => httpClient.GetAsync($"/api/v1/orders/checkouts/{checkoutId}", ct), token);

    public Task<ApiResult<OrderSummaryDto[]>> GetUnfinishedOrdersAsync(CancellationToken token) =>
        SendAsync<OrderSummaryDto[]>(ct => httpClient.GetAsync("/api/v1/orders/unfinished", ct), token);

    /// <summary>What a seller sees on their home page.</summary>
    public Task<ApiResult<SalesDto>> GetSalesAsync(CancellationToken token) =>
        SendAsync<SalesDto>(ct => httpClient.GetAsync("/api/v1/orders/sales", ct), token);

    /// <summary>What needs a retailer, and what is on its way to them.</summary>
    public Task<ApiResult<PurchasesDto>> GetPurchasesAsync(CancellationToken token) =>
        SendAsync<PurchasesDto>(ct => httpClient.GetAsync("/api/v1/orders/purchases", ct), token);

    public Task<ApiResult<SuggestedWholesalersDto>> GetSuggestedWholesalersAsync(CancellationToken token) =>
        SendAsync<SuggestedWholesalersDto>(ct => httpClient.GetAsync("/api/v1/orders/suggested-wholesalers", ct), token);

    public Task<ApiResult<CustomerNewsPageDto>> GetCustomerNewsAsync(int page, CancellationToken token) =>
        SendAsync<CustomerNewsPageDto>(ct => httpClient.GetAsync(
            $"/api/v1/orders/customer-news?page={page.ToString(CultureInfo.InvariantCulture)}", ct), token);

    public Task<ApiResult<CustomerDashboardDto>> GetCustomerDashboardAsync(CancellationToken token) =>
        SendAsync<CustomerDashboardDto>(ct => httpClient.GetAsync("/api/v1/orders/customer-dashboard", ct), token);

    public Task<ApiResult<OrderDto>> GetOrderAsync(Guid id, CancellationToken token) =>
        SendAsync<OrderDto>(ct => httpClient.GetAsync($"/api/v1/orders/{id}", ct), token);

    public Task<ApiResult<OrderPageDto>> GetOrdersAsync(OrderFilter filter, int page, CancellationToken token)
    {
        string query = QueryString.Create(new Dictionary<string, string?>
        {
            ["received"] = filter.Received ? "true" : "false", ["page"] = page.ToString(CultureInfo.InvariantCulture),
            ["search"] = filter.Search, ["status"] = filter.Status?.ToString(), ["invoice"] = filter.Invoice?.ToString(),
            ["from"] = filter.From?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
            ["to"] = filter.To?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)
        }.Where(pair => !string.IsNullOrEmpty(pair.Value))).Value!;
        return SendAsync<OrderPageDto>(ct => httpClient.GetAsync($"/api/v1/orders{query}", ct), token);
    }

    public Task<ApiResult<Done>> MoveOrderAsync(Guid id, OrderProgressInput input, CancellationToken token) =>
        SendAsync(ct => httpClient.PutAsJsonAsync($"/api/v1/orders/{id}/status", input, ct), Nothing, token);

    /// <param name="paymentId">Chosen by the page, so that sending it twice records one payment.</param>
    public Task<ApiResult<Done>> RecordPaymentAsync(Guid orderId, Guid paymentId, PaymentInput input, CancellationToken token) =>
        SendAsync(
            ct => httpClient.PutAsJsonAsync($"/api/v1/orders/{orderId}/payments/{paymentId}", input, ct), Nothing, token);

    public Task<ApiResult<Done>> UndoPaymentAsync(Guid orderId, Guid paymentId, string? reason, CancellationToken token) =>
        SendAsync(
            ct => httpClient.PostAsJsonAsync($"/api/v1/orders/{orderId}/payments/{paymentId}/undoing", new { reason }, ct), Nothing,
            token);

    /// <param name="noteId">Chosen by the page, so that sending it twice makes one credit note.</param>
    public Task<ApiResult<Done>> GiveCreditNoteAsync(
        Guid orderId, Guid noteId, decimal? amount, string? reason, CancellationToken token) =>
        SendAsync(
            ct => httpClient.PutAsJsonAsync($"/api/v1/orders/{orderId}/credit-notes/{noteId}", new { amount, reason }, ct), Nothing,
            token);

    public Task<ApiResult<Done>> ConfirmReceiptAsync(Guid orderId, CancellationToken token) =>
        SendAsync(ct => httpClient.PostAsync($"/api/v1/orders/{orderId}/receipt", null, ct), Nothing, token);

    /// <summary>Writes to the other side of a dispute. The buyer's first message opens it.</summary>
    /// <param name="messageId">Chosen by the page, so that sending it twice writes it once.</param>
    public Task<ApiResult<Done>> WriteAboutDisputeAsync(Guid orderId, Guid messageId, string? text, CancellationToken token) =>
        SendAsync(
            ct => httpClient.PutAsJsonAsync($"/api/v1/orders/{orderId}/dispute/messages/{messageId}", new { text }, ct), Nothing, token);

    public Task<ApiResult<Done>> CloseDisputeAsync(Guid orderId, CancellationToken token) =>
        SendAsync(ct => httpClient.PostAsync($"/api/v1/orders/{orderId}/dispute/closing", null, ct), Nothing, token);

    /// <param name="ratingId">Chosen by the page, so that sending it twice rates once.</param>
    public Task<ApiResult<Done>> RateAsync(
        Guid orderId, Guid ratingId, int? stars, string? text, RatingTopic[] topics, CancellationToken token) =>
        SendAsync(
            ct => httpClient.PutAsJsonAsync($"/api/v1/orders/{orderId}/ratings/{ratingId}", new { stars, text, topics }, ct), Nothing,
            token);

    /// <summary>What sellers think of a member as a buyer.</summary>
    public Task<ApiResult<RatingPageDto>> GetBuyerRatingsAsync(Guid memberId, int page, CancellationToken token) =>
        SendAsync<RatingPageDto>(ct => httpClient.GetAsync($"/api/v1/members/{memberId}/buyer-ratings?page={page}", ct), token);

    /// <param name="withdrawalId">Chosen by the page, so that sending it twice counts once.</param>
    /// <param name="positions">The lines that the buyer doesn't want any more.</param>
    public Task<ApiResult<Done>> WithdrawAsync(Guid orderId, Guid withdrawalId, int[] positions, CancellationToken token) =>
        SendAsync(
            ct => httpClient.PutAsJsonAsync($"/api/v1/orders/{orderId}/withdrawals/{withdrawalId}", new { positions }, ct), Nothing,
            token);

    public Task<StreamedResponse> GetInvoiceAsync(Guid orderId, CancellationToken token) =>
        DownloadAsync($"/api/v1/orders/{orderId}/invoice", token);

    public Task<StreamedResponse> GetCreditNoteAsync(Guid orderId, Guid noteId, CancellationToken token) =>
        DownloadAsync($"/api/v1/orders/{orderId}/credit-notes/{noteId}", token);

    private async Task<StreamedResponse> DownloadAsync(string path, CancellationToken token)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, path);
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
