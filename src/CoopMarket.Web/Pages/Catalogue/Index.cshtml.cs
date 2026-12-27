using System.Net;
using CoopMarket.Web.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;

namespace CoopMarket.Web.Pages.Catalogue;

[Authorize]
[NotWhileSuspended]
[RequireCommerceRole(CommerceRole.Wholesaler, CommerceRole.Retailer, CommerceRole.Customer, CommerceRole.Salesperson)]
public sealed class IndexModel(CoopMarketApiClient api) : PageModel
{
    private static readonly string[] Fields = ["q", "sort", "min", "max", "seller", "stock", "moq", "category", "county", "rating"];
    private readonly Dictionary<string, string?> _values = [];
    public SearchPageDto? Results { get; private set; }
    public Stack<CategoryDto> Breadcrumbs { get; } = new();
    public CategoryDto? Category { get; private set; }
    public int Number { get; private set; }
    public bool Invalid { get; private set; }
    public string? Value(string key) => _values.GetValueOrDefault(key);
    public IEnumerable<KeyValuePair<string, string?>> Filters => _values.Where(x => x.Key is not ("q" or "sort"));

    public string Label(string key, string? value) => key switch
    {
        "min" => $"From €{value}",
        "max" => $"Up to €{value}",
        "moq" => $"Minimum order up to {value}",
        "rating" => $"{value}+ stars",
        "category" => Results?.Categories.FirstOrDefault(c => c.Id.ToString() == value)?.Path ?? "Category",
        "stock" => value == "available" ? "In stock" : "Out of stock",
        "county" => value == "collection" ? "Collection" : $"Delivery to {value}",
        _ => value ?? ""
    };

    public QueryString Query(string? remove = null, int number = 1, bool clear = false)
    {
        var values = _values.Where(x => x.Key != remove && (!clear || x.Key is "q" or "sort"))
            .ToDictionary(x => x.Key, x => x.Value);
        if (number > 1)
            values["number"] = number.ToString(System.Globalization.CultureInfo.InvariantCulture);
        return QueryString.Create(values);
    }

    public async Task<IActionResult> OnGetAsync(int? number, CancellationToken token)
    {
        Number = Math.Clamp(number ?? 1, 1, 1000000);
        foreach (var field in Fields)
            if (Request.Query[field].ToString().Trim() is { Length: > 0 } value)
                _values[field] = value;
        var response = await api.SearchProductsAsync(Query(number: Number), token);
        if (response.Status == HttpStatusCode.Forbidden)
            return Forbid();
        Invalid = response.Status == HttpStatusCode.BadRequest;
        Results = response.Value;
        if (Results is not null && Guid.TryParse(Value("category"), out var categoryId))
        {
            var categories = Results.Categories.ToDictionary(c => c.Id);
            Category = categories.GetValueOrDefault(categoryId);
            if (Category is null)
                return NotFound();
            for (var entry = Category; entry is not null; entry = entry.ParentId is { } id ? categories[id] : null)
                Breadcrumbs.Push(entry);
        }
        return Page();
    }

    public async Task<IActionResult> OnGetImageAsync(Guid id, Guid imageId, CancellationToken token)
    {
        Response.Headers.CacheControl = "private, no-store";
        var image = await api.CatalogueImageAsync(id, imageId, token);
        return image.Value is { } bytes ? File(bytes, "image/jpeg") : NotFound();
    }
}
