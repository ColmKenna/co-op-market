using System.Globalization;
using System.Net;
using CoopMarket.Web.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;

namespace CoopMarket.Web.Pages.Catalogue;

[Authorize]
[NotWhileSuspended]
[RequireCommerceRole(CommerceRole.Wholesaler, CommerceRole.Retailer, CommerceRole.Customer, CommerceRole.Salesperson)]
public sealed class IndexModel(CoopMarketApiClient api, IConfiguration? configuration = null) : PageModel
{
    private static readonly string[] Fields = ["q", "sort", "min", "max", "seller", "stock", "moq", "category", "county", "rating"];
    private readonly Dictionary<string, string?> _values = [];
    public SearchPageDto? Results { get; private set; }
    public Stack<CategoryDto> Breadcrumbs { get; } = new();
    public CategoryDto? SelectedCategory { get; private set; }
    public CategoryDto[] Categories { get; private set; } = [];
    public CategoryDto[] Roots { get; private set; } = [];
    public int CategorySlots { get; private set; }
    public int SellerSlots { get; private set; }
    public SellerFilterDto[] Sellers { get; private set; } = [];
    public HashSet<Guid> SelectedSellers { get; } = [];
    public string SellerName(Guid id) => Sellers.FirstOrDefault(s => s.Id == id)?.Name ?? "Unavailable seller";
    public string[] Counties { get; private set; } = [];
    public int Number { get; private set; }
    public bool HasFilterErrors => !ModelState.IsValid;
    public bool ApiFailed => Results is null && !HasFilterErrors;

    // Keep the submitted strings, including malformed numbers, available for correction.
    public string? Q => _values.GetValueOrDefault("q");
    public string? Sort => _values.GetValueOrDefault("sort");
    public string? Min => _values.GetValueOrDefault("min");
    public string? Max => _values.GetValueOrDefault("max");
    public string? Moq => _values.GetValueOrDefault("moq");
    public string? Rating => _values.GetValueOrDefault("rating");
    public string? Seller => _values.GetValueOrDefault("seller");
    public string? Category => _values.GetValueOrDefault("category");
    public string? Stock => _values.GetValueOrDefault("stock");
    public string? County => _values.GetValueOrDefault("county");
    public IEnumerable<KeyValuePair<string, string?>> Filters => _values.Where(x => x.Key is not ("q" or "sort"));

    public string Label(string key, string? value) => key switch
    {
        "min" => $"From €{value}",
        "max" => $"Up to €{value}",
        "moq" => $"Minimum order up to {value}",
        "rating" => $"{value}+ stars",
        "category" => SelectedCategory?.Path ?? "Category",
        "stock" => value == "available" ? "In stock" : "Out of stock",
        "county" => value == "collection" ? "Collection" : $"Delivery to {value}",
        _ => value ?? ""
    };

    public QueryString Query(string? remove = null, int number = 1, bool clear = false, Guid? category = null,
        Guid? removeSeller = null)
    {
        var values = _values.Where(x => x.Key != remove && (!clear || x.Key is "q" or "sort"))
            .ToDictionary(x => x.Key, x => x.Value);
        if (category is { } id)
            values["category"] = id.ToString();
        if (number > 1)
            values["number"] = number.ToString(CultureInfo.InvariantCulture);
        var query = QueryString.Create(values);
        if (!clear)
            foreach (Guid seller in SelectedSellers)
                if (seller != removeSeller)
                    query = query.Add("business", seller.ToString());
        return query;
    }

    public async Task<IActionResult> OnGetAsync(int? number, CancellationToken token)
    {
        Number = Math.Clamp(number ?? 1, 1, 1_000_000);
        ReadFilters();
        if (ModelState.IsValid && await SearchAsync(token) is { } failure)
            return failure;
        if (await LoadOptionsAsync(token) is { } refused)
            return refused;
        return ResolveCategory();
    }

    public async Task<IActionResult> OnPostVisitAsync(Guid id, CancellationToken token)
    {
        if (!ModelState.IsValid || id == Guid.Empty)
            return BadRequest();
        var result = await api.RecordCategoryVisitAsync(id, token);
        return StatusCode((int)(result.Status ?? HttpStatusCode.ServiceUnavailable));
    }

    private void ReadFilters()
    {
        foreach (var field in Fields)
            if (Request.Query[field].ToString().Trim() is { Length: > 0 } value)
                _values[field] = value;

        foreach (string? seller in Request.Query["business"])
        {
            if (Guid.TryParse(seller, out Guid id))
                SelectedSellers.Add(id);
            else
                ModelState.TryAddModelError("business", "Choose a seller from the list.");
        }

        // A malformed query value would fail API parameter binding before it can return field errors.
        CheckFilterFormats();
    }

    private async Task<IActionResult?> SearchAsync(CancellationToken token)
    {
        var response = await api.SearchProductsAsync(Query(number: Number), token);
        if (response.Status == HttpStatusCode.Forbidden)
            return Forbid();
        if (response.Status == HttpStatusCode.BadRequest)
        {
            ModelState.AddErrors(response);
            if (ModelState.IsValid)
                ModelState.AddModelError("", "Check the prices, quantities and selected filters, then search again.");
        }
        Results = response.Value;
        return null;
    }

    private async Task<IActionResult?> LoadOptionsAsync(CancellationToken token)
    {
        SearchPageDto? options = Results;
        if (HasFilterErrors)
        {
            // Only reuse the dropdown options. Never show unfiltered products as search results.
            var fallback = await api.SearchProductsAsync(QueryString.Empty, token);
            if (fallback.Status == HttpStatusCode.Forbidden)
                return Forbid();
            options = fallback.Value;
        }
        Categories = options?.Categories ?? [];
        Counties = options?.Counties ?? [];
        Roots = [.. Categories.Where(c => c.ParentId is null).OrderBy(c => c.PopularityRank)];
        // The two configured baselines together cap the collapsed sidebar. Only roots use slots.
        int categories = Math.Clamp(configuration?.GetValue("CatalogueFilters:CategorySlots", 5) ?? 5, 1, 100);
        int sellers = Math.Clamp(configuration?.GetValue("CatalogueFilters:SellerSlots", 5) ?? 5, 1, 100);
        Sellers = options?.Sellers ?? [];
        CategorySlots = categories + Math.Max(0, sellers - Sellers.Length);
        SellerSlots = sellers + Math.Max(0, categories - Roots.Length);
        return null;
    }

    private IActionResult ResolveCategory()
    {
        if (Results is not null && Guid.TryParse(Category, out var categoryId))
        {
            var categories = Categories.ToDictionary(c => c.Id);
            SelectedCategory = categories.GetValueOrDefault(categoryId);
            if (SelectedCategory is null)
                return NotFound();
            for (var entry = SelectedCategory; entry is not null; entry = entry.ParentId is { } id ? categories[id] : null)
                Breadcrumbs.Push(entry);
        }
        return Page();
    }

    private void CheckFilterFormats()
    {
        const NumberStyles price = NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint;
        if (Min is not null && !decimal.TryParse(Min, price, CultureInfo.InvariantCulture, out _))
            ModelState.AddModelError("min", "Enter a minimum price in euro, for example 2.50.");
        if (Max is not null && !decimal.TryParse(Max, price, CultureInfo.InvariantCulture, out _))
            ModelState.AddModelError("max", "Enter a maximum price in euro, for example 5.00.");
        if (Moq is not null && !int.TryParse(Moq, CultureInfo.InvariantCulture, out _))
            ModelState.AddModelError("moq", "Enter a whole number of 1 or more.");
        if (Rating is not null && !int.TryParse(Rating, CultureInfo.InvariantCulture, out _))
            ModelState.AddModelError("rating", "Choose a rating from 1 to 5 stars.");
        if (Category is not null && !Guid.TryParse(Category, out _))
            ModelState.AddModelError("category", "Choose a category from the list.");
        if (ModelState["number"]?.Errors.Count > 0)
        {
            ModelState.Remove("number");
            ModelState.AddModelError("", "The page number is invalid. Search again to start on the first page.");
        }
    }
}
