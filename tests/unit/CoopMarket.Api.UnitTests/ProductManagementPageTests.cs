using System.Net;
using CoopMarket.Web.Pages.Products;
using CoopMarket.Web.Services;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using static CoopMarket.Api.UnitTests.CataloguePageTestClient;

namespace CoopMarket.Api.UnitTests;

public sealed class ProductManagementPageTests
{
    [Theory]
    [InlineData("delivery", "These settings changed.")]
    [InlineData("prices", "The product changed elsewhere.")]
    [InlineData("inventory", "Stock or product details changed.")]
    [InlineData("edit", "The product changed elsewhere.")]
    [InlineData("delete", "The product changed elsewhere.")]
    public async Task Should_RedirectWithContextAndWarning_When_ProductChanged(string form, string warning)
    {
        using var client = new CataloguePageTestClient(_ => new(HttpStatusCode.Conflict));
        var id = Guid.NewGuid();
        var (page, result) = await SubmitAsync(client.Api, form, id);
        var redirect = Assert.IsType<RedirectToPageResult>(result);
        bool edit = form is "edit" or "delete";
        if (form != "delivery")
            Assert.Equal(id, redirect.RouteValues![edit ? "edit" : "id"]);
        Assert.StartsWith(warning, Assert.IsType<string>(page.TempData[edit ? "ProductWarning" : "Warning"]));
        Assert.False(page.TempData.ContainsKey("StatusMessage"));
    }

    [Theory]
    [InlineData("delivery")]
    [InlineData("prices")]
    [InlineData("inventory")]
    [InlineData("edit")]
    [InlineData("delete")]
    public async Task Should_ForbidWithoutRedirect_When_PostIsRefused(string form)
    {
        using var client = new CataloguePageTestClient(_ => new(HttpStatusCode.Forbidden));
        var (_, result) = await SubmitAsync(client.Api, form, Guid.NewGuid());
        Assert.IsType<ForbidResult>(result);
    }

    [Fact]
    public async Task Should_ClearEditButKeepBusiness_When_DeleteSucceeds()
    {
        using var client = new CataloguePageTestClient(_ => new(HttpStatusCode.NoContent));
        var (page, result) = await SubmitAsync(client.Api, "delete", Guid.NewGuid());
        var redirect = Assert.IsType<RedirectToPageResult>(result);
        Assert.Null(redirect.RouteValues!["edit"]);
        Assert.Equal(((IndexModel)page).Business, redirect.RouteValues["business"]);
        Assert.Equal("Product deleted.", page.TempData["StatusMessage"]);
    }

    [Theory]
    [InlineData(0, 1)]
    [InlineData(99, 100)]
    [InlineData(100, 100)]
    public async Task Should_OnlyReloadAndKeepPrices_When_AddingRows(int initial, int expected)
    {
        using var client = new CataloguePageTestClient(request =>
        {
            Assert.Equal(HttpMethod.Get, request.Method);
            return Json(new SellerPricingDto("Jam", "new", CommerceRole.Wholesaler, 1, 10, true, 0, null, null, null, [], null));
        });
        var page = Page(new PricesModel(client.Api) { UnitPrice = 5, Version = "old" });
        for (int i = 0; i < initial; i++)
            page.Rows.Add(new());
        Assert.IsType<PageResult>(await page.OnPostAsync(Guid.NewGuid(), true, default));
        Assert.Equal(expected, page.Rows.Count);
        Assert.Equal(5m, page.UnitPrice);
        Assert.Equal("old", page.Version);
        Assert.Equal("Jam", page.Product!.Name);
    }

    [Fact]
    public async Task Should_PreserveFieldError_When_DeliveryIsInvalid()
    {
        using var client = new CataloguePageTestClient(_ =>
            Json(new { errors = new { fees = new[] { "Invalid fee" } } }, HttpStatusCode.BadRequest));
        var page = Page(new DeliveryModel(client.Api));
        Assert.IsType<PageResult>(await page.OnPostAsync(default));
        Assert.Equal("Invalid fee", Assert.Single(page.ModelState["fees"]!.Errors).ErrorMessage);
        Assert.Single(page.ModelState);
    }

    [Fact]
    public async Task Should_KeepForbiddenResult_When_InventoryReloadIsRefused()
    {
        using var client = new CataloguePageTestClient(request =>
            new(request.Method == HttpMethod.Get ? HttpStatusCode.Forbidden : HttpStatusCode.ServiceUnavailable));
        var page = Page(new InventoryModel(client.Api));
        Assert.IsType<ForbidResult>(await page.OnPostAsync(Guid.NewGuid(), default));
        Assert.Equal("Unable to update inventory. Please try again.", Assert.Single(page.ModelState[""]!.Errors).ErrorMessage);
    }

    private static async Task<(PageModel, IActionResult)> SubmitAsync(CoopMarketApiClient api, string form, Guid id)
    {
        switch (form)
        {
            case "delivery":
                var delivery = Page(new DeliveryModel(api));
                return (delivery, await delivery.OnPostAsync(default));
            case "inventory":
                var inventory = Page(new InventoryModel(api));
                return (inventory, await inventory.OnPostAsync(id, default));
            case "prices":
                var prices = Page(new PricesModel(api));
                return (prices, await prices.OnPostAsync(id, false, default));
            default:
                var session = new ActiveCommerceSession(api, new RoleSessionCookie(new EphemeralDataProtectionProvider()));
                var edit = Page(new IndexModel(api, session) { Edit = id, Business = Guid.NewGuid(), Version = "v" });
                return (edit, form == "delete" ? await edit.OnPostChangeAsync("delete", null, true, default)
                    : await edit.OnPostAsync(default));
        }
    }
}
