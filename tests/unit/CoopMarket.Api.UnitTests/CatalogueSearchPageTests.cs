using System.Net;
using CoopMarket.Web.Pages.Catalogue;
using CoopMarket.Web.Services;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using static CoopMarket.Api.UnitTests.CataloguePageTestClient;

namespace CoopMarket.Api.UnitTests;

public sealed class CatalogueSearchPageTests
{
    [Theory]
    [InlineData("min", "1,5")]
    [InlineData("max", "bad")]
    [InlineData("moq", "1.5")]
    [InlineData("rating", "0.5")]
    [InlineData("category", "missing")]
    public async Task Should_KeepInvalidInputAndOnlyLoadOptions_When_FormatIsInvalid(string key, string value)
    {
        using var client = new CataloguePageTestClient(request =>
        {
            Assert.Empty(request.RequestUri!.Query);
            return Json(new SearchPageDto([], 12, false, ["Cork"], []));
        });
        var page = Page(new IndexModel(client.Api), $"?{key}={value}");
        Assert.IsType<PageResult>(await page.OnGetAsync(1, default));
        Assert.Null(page.Results);
        Assert.Equal("Cork", Assert.Single(page.Counties));
        Assert.Equal(value, Assert.Single(page.Filters).Value);
        Assert.Single(page.ModelState[key]!.Errors);
        Assert.False(page.ApiFailed);
    }

    [Fact]
    public async Task Should_TrimQueryClampPageAndBuildRootFirstBreadcrumbs_When_CategorySelected()
    {
        var root = new CategoryDto(Guid.NewGuid(), "Food");
        var child = new CategoryDto(Guid.NewGuid(), "Food / Jam", ParentId: root.Id);
        using var client = new CataloguePageTestClient(request =>
        {
            Assert.Equal($"?q=jam&category={child.Id}&number=1000000", request.RequestUri!.Query);
            return Json(new SearchPageDto([], 0, false, [], [child, root]));
        });
        var page = Page(new IndexModel(client.Api), $"?q=%20jam%20&category={child.Id}&ignored=yes");
        Assert.IsType<PageResult>(await page.OnGetAsync(int.MaxValue, default));
        Assert.Equal([root, child], page.Breadcrumbs.ToArray());
        Assert.Equal(child, page.SelectedCategory);
        Assert.Equal("?q=jam", page.Query(clear: true).Value);
    }

    [Theory]
    [InlineData(9, 1, 9, 5)]
    [InlineData(2, 9, 5, 8)]
    [InlineData(9, 9, 5, 5)]
    public async Task Should_ShareOnlyUnusedRootAndSellerSlots(int roots, int sellers, int categoryLimit, int sellerLimit)
    {
        CategoryDto[] categories = [.. Enumerable.Range(1, roots)
            .Select(i => new CategoryDto(Guid.NewGuid(), $"Root {i}", PopularityRank: roots - i + 1))];
        var child = new CategoryDto(Guid.NewGuid(), "Child", ParentId: categories[0].Id);
        SellerFilterDto[] options = [.. Enumerable.Range(1, sellers).Select(i => new SellerFilterDto(Guid.NewGuid(), $"Shop {i}", false))];
        using var client = new CataloguePageTestClient(_ => Json(new SearchPageDto([], 0, false, [], [.. categories, child], options)));
        var page = Page(new IndexModel(client.Api), "?q=eggs&sort=price");
        Assert.IsType<PageResult>(await page.OnGetAsync(2, default));
        Assert.Equal(categories[^1], page.Roots[0]);
        Assert.Equal(categoryLimit, page.CategorySlots);
        Assert.Equal(sellerLimit, page.SellerSlots);
        Assert.Equal($"?q=eggs&sort=price&category={child.Id}", page.Query(category: child.Id).Value);
    }

    [Fact]
    public async Task Should_ReturnNotFound_When_SelectedCategoryNoLongerExists()
    {
        using var client = new CataloguePageTestClient(_ => Json(new SearchPageDto([], 0, false, [], [])));
        var page = Page(new IndexModel(client.Api), $"?category={Guid.NewGuid()}");
        Assert.IsType<NotFoundResult>(await page.OnGetAsync(1, default));
    }

    [Theory]
    [InlineData("?rating=x")]
    [InlineData("?q=bread")]
    public async Task Should_RespectForbidden_OnSearchOrFallback(string query)
    {
        using var client = new CataloguePageTestClient(_ => new(HttpStatusCode.Forbidden));
        var page = Page(new IndexModel(client.Api), query);
        Assert.IsType<ForbidResult>(await page.OnGetAsync(null, default));
    }
}
