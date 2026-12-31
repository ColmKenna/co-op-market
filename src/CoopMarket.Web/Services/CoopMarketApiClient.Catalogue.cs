namespace CoopMarket.Web.Services;

public sealed partial class CoopMarketApiClient
{
    public Task<ApiResult<Done>> RecordCategoryVisitAsync(Guid id, CancellationToken token) =>
        SendAsync(ct => httpClient.PostAsync($"/api/v1/catalogue/categories/{id}/visits", null, ct), Nothing, token);

    public Task<ApiResult<RestockDto[]>> RestockRequestsAsync(CancellationToken token) =>
        SendAsync<RestockDto[]>(ct => httpClient.GetAsync("/api/v1/catalogue/me/restock", ct), token);

    public Task<ApiResult<Done>> SetRestockAsync(Guid id, bool subscribe, CancellationToken token)
    {
        string url = $"/api/v1/catalogue/products/{id}/restock";
        return SendAsync(ct => subscribe ? httpClient.PutAsync(url, null, ct) : httpClient.DeleteAsync(url, ct), Nothing, token);
    }

    public Task<ApiResult<ProductDetailsDto>> BrowseProductAsync(Guid id, int? quantity, CancellationToken token) =>
        SendAsync<ProductDetailsDto>(ct => httpClient.GetAsync($"/api/v1/catalogue/products/{id}" +
            (quantity is null ? "" : $"?quantity={quantity}"), ct), token);

    public Task<ApiResult<SellerProfileDto>> BrowseSellerAsync(Guid id, CommerceRole role, CancellationToken token) =>
        SendAsync<SellerProfileDto>(ct => httpClient.GetAsync($"/api/v1/catalogue/sellers/{id}/{role}", ct), token);

    internal Task<ApiResult<SellerProfileDto>> GetStorefrontAsync(Guid id, CommerceRole role, int page, CancellationToken token) =>
        SendAsync<SellerProfileDto>(ct => httpClient.GetAsync($"/api/v1/catalogue/sellers/{id}/{role}?page={page}", ct), token);

    /// <summary>What buyers think of a seller.</summary>
    public Task<ApiResult<RatingPageDto>> GetSellerRatingsAsync(Guid id, CommerceRole role, int page, CancellationToken token) =>
        SendAsync<RatingPageDto>(ct => httpClient.GetAsync($"/api/v1/catalogue/sellers/{id}/{role}/ratings?page={page}", ct), token);

    public Task<ApiResult<SearchPageDto>> SearchProductsAsync(QueryString query, CancellationToken token) =>
        SendAsync<SearchPageDto>(ct => httpClient.GetAsync($"/api/v1/catalogue/products{query}", ct), token);

    public Task<StreamedResponse> CatalogueImageAsync(Guid id, Guid imageId, string? ifNoneMatch, CancellationToken token) =>
        StreamImageAsync($"/api/v1/catalogue/products/{id}/images/{imageId}", ifNoneMatch, token);

    public Task<ApiResult<DeliveryDto>> GetDeliveryAsync(CancellationToken token) =>
        SendAsync<DeliveryDto>(ct => httpClient.GetAsync("/api/v1/catalogue/me/delivery", ct), token);

    public Task<ApiResult<Done>> SaveDeliveryAsync(DeliveryDto input, CancellationToken token) =>
        SendAsync(ct => httpClient.PutAsJsonAsync("/api/v1/catalogue/me/delivery", input, ct), Nothing, token);

    /// <summary>What the seller has for sale and is running out of.</summary>
    public Task<ApiResult<LowStockDto>> GetLowStockAsync(CancellationToken token) =>
        SendAsync<LowStockDto>(ct => httpClient.GetAsync("/api/v1/catalogue/me/low-stock", ct), token);

    public Task<ApiResult<InventoryDto>> GetInventoryAsync(Guid id, CancellationToken token) =>
        SendAsync<InventoryDto>(ct => httpClient.GetAsync($"/api/v1/catalogue/me/products/{id}/inventory", ct), token);

    public Task<ApiResult<Done>> SaveInventoryAsync(Guid id, StockInput input, CancellationToken token) =>
        SendAsync(ct => httpClient.PutAsJsonAsync($"/api/v1/catalogue/me/products/{id}/inventory", input, ct), Nothing, token);

    public Task<ApiResult<SellerPricingDto>> GetPricesAsync(Guid id, CancellationToken token) =>
        SendAsync<SellerPricingDto>(ct => httpClient.GetAsync($"/api/v1/catalogue/me/products/{id}/prices", ct), token);

    public Task<ApiResult<Done>> SavePricesAsync(Guid id, PriceChangeDto input, CancellationToken token) =>
        SendAsync(ct => httpClient.PutAsJsonAsync($"/api/v1/catalogue/me/products/{id}/prices", input, ct), Nothing, token);

    /// <param name="business">The wholesaler that a salesperson works for. Null for sellers.</param>
    public Task<ApiResult<SellerCatalogueDto>> GetProductsAsync(Guid? business, CancellationToken cancellationToken) =>
        SendAsync<SellerCatalogueDto>(
            token => httpClient.GetAsync($"/api/v1/catalogue/me/products{For(business)}", token), cancellationToken);

    internal Task<ApiResult<SellerCatalogueDto>> GetProductPageAsync(
        Guid? business, Guid? edit, bool low, int page, CancellationToken token)
    {
        string url = $"/api/v1/catalogue/me/products?page={page}&low={low}";
        if (business.HasValue)
            url += $"&business={business}";
        if (edit.HasValue)
            url += $"&edit={edit}";
        return SendAsync<SellerCatalogueDto>(ct => httpClient.GetAsync(url, ct), token);
    }

    /// <summary>Who changed a product, the latest first.</summary>
    public Task<ApiResult<ProductChangeDto[]>> GetProductChangesAsync(Guid id, CancellationToken token) =>
        SendAsync<ProductChangeDto[]>(ct => httpClient.GetAsync($"/api/v1/catalogue/me/products/{id}/changes", ct), token);

    public Task<ApiResult<ProductCreatedDto>> EditProductAsync(Guid id, DraftInput input, CancellationToken token) =>
        SendAsync<ProductCreatedDto>(ct => httpClient.PutAsJsonAsync($"/api/v1/catalogue/me/products/{id}", input, ct), token);

    public Task<ApiResult<Done>> ChangeProductAsync(Guid id, string version, string action, Guid? imageId,
        bool confirm, CancellationToken token) =>
        SendAsync(ct => httpClient.PostAsJsonAsync($"/api/v1/catalogue/me/products/{id}/actions",
            new { version, action, imageId, confirm }, ct), Nothing, token);

    public Task<StreamedResponse> ProductImageAsync(Guid id, Guid imageId, string? ifNoneMatch, CancellationToken token) =>
        StreamImageAsync($"/api/v1/catalogue/me/products/{id}/images/{imageId}", ifNoneMatch, token);

    public Task<ApiResult<Done>> UploadProductImagesAsync(Guid id, string version,
        IEnumerable<IFormFile> photos, CancellationToken token) =>
        SendAsync(async ct =>
        {
            using var form = new MultipartFormDataContent();
            form.Add(new StringContent(version), "version");
            AddPhotos(form, photos, ct);
            return await httpClient.PostAsync($"/api/v1/catalogue/me/products/{id}/images", form, ct);
        }, Nothing, token);

    /// <param name="business">The wholesaler that a salesperson works for. Null for sellers.</param>
    public Task<ApiResult<ProductCreatedDto>> CreateDraftAsync(Guid? business, DraftInput input, CancellationToken cancellationToken) =>
        SendAsync<ProductCreatedDto>(
            token => httpClient.PostAsJsonAsync($"/api/v1/catalogue/me/products{For(business)}", input, token), cancellationToken);

    private static string For(Guid? business) => business is null ? "" : $"?business={business}";
}
