using CoopMarket.Web.Services;
using Microsoft.AspNetCore.Mvc;

namespace CoopMarket.Web.Components;

/// <summary>The wholesalers whose products a salesperson can manage. Shows nothing while they represent none.</summary>
public sealed class RepresentedCataloguesViewComponent(CoopMarketApiClient api) : ViewComponent
{
    public async Task<IViewComponentResult> InvokeAsync() =>
        (await api.GetSalespersonAffiliationsAsync(HttpContext.RequestAborted)).Value is { Active.Count: > 0 } affiliations
            ? View(affiliations)
            : Content("");
}
