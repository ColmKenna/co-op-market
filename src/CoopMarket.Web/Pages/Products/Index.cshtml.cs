using System.Net;
using CoopMarket.Web.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;

namespace CoopMarket.Web.Pages.Products;

[Authorize]
[RequestSizeLimit(101 * 1024 * 1024)]
[NotWhileSuspended]
[RequireCommerceRole(CommerceRole.Wholesaler, CommerceRole.Retailer, CommerceRole.Salesperson)]
public sealed class IndexModel(CoopMarketApiClient api, ActiveCommerceSession commerceSession) : PageModel
{
    [BindProperty] public string? Name { get; set; }
    [BindProperty] public string? Sku { get; set; }
    [BindProperty] public string? Brand { get; set; }
    [BindProperty] public string? Tags { get; set; }
    [BindProperty] public string? Highlights { get; set; }
    [BindProperty] public string? Specifications { get; set; }
    [BindProperty] public string? Description { get; set; }
    [BindProperty] public string? Unit { get; set; }
    [BindProperty] public int MinimumOrderQuantity { get; set; } = 1;
    [BindProperty] public bool IsFinalSale { get; set; }
    [BindProperty] public Guid? CategoryId { get; set; }
    [BindProperty] public string? NewCategory { get; set; }
    [BindProperty] public bool PublishOnCompletion { get; set; }

    public SellerCatalogueDto? Catalogue { get; private set; }
    public bool SaveFailed { get; private set; }

    [BindProperty(SupportsGet = true)] public Guid? Edit { get; set; }
    [BindProperty] public string? Version { get; set; }

    /// <summary>Whether to list only what is for sale and running out.</summary>
    [BindProperty(SupportsGet = true)] public bool Low { get; set; }

    public IEnumerable<SellerProductDto> Listed =>
        Catalogue!.Products.Where(product => !Low || (product.State == "Active" && product.StockStatus != "In stock"));

    public SellerProductDto? Selected { get; private set; }

    /// <summary>Whose products a salesperson manages. Null for sellers.</summary>
    [BindProperty(SupportsGet = true)] public Guid? Business { get; set; }

    /// <summary>Who changed the selected product. Null when that can't be shown.</summary>
    public ProductChangeDto[]? Changes { get; private set; }

    public static string Describe(ProductChangeKind kind) => kind switch
    {
        ProductChangeKind.Created => "Created",
        ProductChangeKind.DetailsChanged => "Details changed",
        ProductChangeKind.PricesChanged => "Prices changed",
        ProductChangeKind.StockChanged => "Stock changed",
        ProductChangeKind.ImagesChanged => "Images changed",
        ProductChangeKind.Published => "Published",
        ProductChangeKind.Paused => "Paused",
        ProductChangeKind.ReturnedToDraft => "Returned to draft",
        _ => throw new ArgumentOutOfRangeException(nameof(kind), kind, null)
    };

    public async Task<IActionResult> OnGetAsync(CancellationToken token)
    {
        // A salesperson chooses a wholesaler first. Sellers only have their own products.
        if (Business is null && (await commerceSession.GetAsync(HttpContext, token))?.ActiveRole == CommerceRole.Salesperson)
            return RedirectToPage("/Commerce/Wholesalers");
        return await LoadAsync(true, token);
    }

    public async Task<IActionResult> OnGetImageAsync(Guid id, Guid imageId, CancellationToken token)
    {
        Response.Headers.CacheControl = "private, no-store";
        var image = await api.ProductImageAsync(id, imageId, token);
        if (image.Status == HttpStatusCode.Forbidden)
            return Forbid();
        return image.Value is { } bytes ? File(bytes, "image/jpeg") : NotFound();
    }

    private async Task<IActionResult> LoadAsync(bool populate, CancellationToken token)
    {
        ApiResult<SellerCatalogueDto> result = await api.GetProductsAsync(Business, token);
        if (result.Status == HttpStatusCode.Forbidden)
            return Forbid();
        Catalogue = result.Value;
        if (Catalogue is null || Edit is null)
            return Page();
        Selected = Catalogue.Products.SingleOrDefault(p => p.Id == Edit);
        if (Selected is null)
            return Forbid();
        Changes = (await api.GetProductChangesAsync(Selected.Id, token)).Value;
        if (populate)
        {
            Name = Selected.Name;
            Brand = Selected.Brand;
            Tags = Selected.Tags;
            Highlights = Selected.Highlights;
            Specifications = Selected.Specifications;
            Description = Selected.Description;
            Sku = Selected.Sku;
            Unit = Selected.Unit;
            MinimumOrderQuantity = Selected.MinimumOrderQuantity;
            IsFinalSale = Selected.IsFinalSale;
            CategoryId = Selected.CategoryId;
            PublishOnCompletion = Selected.PublishOnCompletion;
            Version = Selected.Version;
        }
        return Page();
    }

    public async Task<IActionResult> OnPostAsync(CancellationToken token)
    {
        if (!ModelState.IsValid)
            return await LoadAsync(false, token);
        var input = new DraftInput(Name, Sku, Description, Unit, MinimumOrderQuantity,
            CategoryId, NewCategory, PublishOnCompletion, Version, Brand, Tags, Highlights, Specifications, IsFinalSale);
        var result = Edit is { } id
            ? await api.EditProductAsync(id, input, token)
            : await api.CreateDraftAsync(Business, input, token);
        if (result.Value is not null)
        {
            TempData["StatusMessage"] = Edit is null ? "Product saved as a draft." : "Product updated.";
            return RedirectToPage(new { edit = Edit, business = Business });
        }
        if (result.Status == HttpStatusCode.Forbidden)
            return Forbid();
        if (result.Status == HttpStatusCode.Conflict)
            return Stale();
        SaveFailed = !ModelState.AddErrors(result);
        return await LoadAsync(false, token);
    }

    public async Task<IActionResult> OnPostChangeAsync(string action, Guid? imageId, bool confirm, CancellationToken token)
    {
        if (Edit is not { } id || string.IsNullOrEmpty(Version) || string.IsNullOrEmpty(action))
            return BadRequest();
        var result = await api.ChangeProductAsync(id, Version, action, imageId, confirm, token);
        return await FinishAsync(result, action == "delete", token);
    }

    public async Task<IActionResult> OnPostUploadAsync(List<IFormFile> photos, CancellationToken token)
    {
        if (Edit is not { } id || string.IsNullOrEmpty(Version))
            return BadRequest();
        if (photos.Count is 0 or > 10 || photos.Any(p => p.Length > 10 * 1024 * 1024))
        {
            ModelState.AddModelError("Product", "Choose up to 10 images of 10 MB or smaller each.");
            return await LoadAsync(true, token);
        }
        return await FinishAsync(await api.UploadProductImagesAsync(id, Version, photos, token), false, token);
    }

    private async Task<IActionResult> FinishAsync(ApiResult<Done> result, bool deleted, CancellationToken token)
    {
        if (result.Value is not null)
        {
            TempData["StatusMessage"] = deleted ? "Product deleted." : "Product updated.";
            return RedirectToPage(new { edit = deleted ? null : Edit, business = Business });
        }
        if (result.Status == HttpStatusCode.Forbidden)
            return Forbid();
        if (result.Status == HttpStatusCode.Conflict)
            return Stale();
        SaveFailed = !ModelState.AddErrors(result);
        return await LoadAsync(true, token);
    }

    private IActionResult Stale()
    {
        TempData["ProductWarning"] = "The product changed elsewhere. Review the latest details and try again.";
        return RedirectToPage(new { edit = Edit, business = Business });
    }
}
