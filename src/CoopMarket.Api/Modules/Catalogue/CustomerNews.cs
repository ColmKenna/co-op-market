using CoopMarket.Api.Modules.Catalogue.Data;
using CoopMarket.Api.Modules.Commerce;
using CoopMarket.Api.Modules.Commerce.Data;
using CoopMarket.Api.Pagination;
using CoopMarket.Api.Places;

namespace CoopMarket.Api.Modules.Catalogue;

internal sealed record CustomerUpdate(Guid Id, string Name, string SellerName, DateOnly ListedOn,
    decimal UnitPrice, string Unit, string VatLabel, DateOnly? SaleUntil);

internal sealed record CustomerNewsPage(IReadOnlyList<CustomerUpdate> Items, bool HasMore);

internal static class CustomerNews
{
    internal static string? CountyOf(string? place)
    {
        if (place is null)
            return null;
        return DeliveryEndpoints.Counties.Contains(place) ? place : DeliveryEndpoints.SplitPlace(place).County;
    }

    internal static async Task<CustomerNewsPage> ReadAsync(IQueryable<Product> available,
        Dictionary<(Guid Id, CommerceRole Role), VisibleSeller> sellers, string? county, Guid[] delivering,
        DateOnly today, int page, int size, CancellationToken token)
    {
        if (county is null)
            return new CustomerNewsPage([], false);

        // Only page after matching both the business and the role visible to this buyer.
        HashSet<Guid> servesCounty = [.. delivering];
        var local = sellers.Values.Where(s => servesCounty.Contains(s.Id) || CountyOf(s.Place) == county)
            .ToLookup(s => s.Role, s => s.Id);
        Guid[] wholesalers = [.. local[CommerceRole.Wholesaler]];
        Guid[] retailers = [.. local[CommerceRole.Retailer]];
        if (wholesalers.Length == 0 && retailers.Length == 0)
            return new CustomerNewsPage([], false);

        var (items, more) = await available
            .Where(p => p.PublishedAtUtc != null &&
                ((p.SellerRole == CommerceRole.Wholesaler && wholesalers.Contains(p.BusinessId)) ||
                 (p.SellerRole == CommerceRole.Retailer && retailers.Contains(p.BusinessId))))
            .OrderByDescending(p => p.SalePrice != null && p.SaleFrom <= today && p.SaleUntil >= today)
            .ThenByDescending(p => p.PublishedAtUtc).ThenBy(p => p.Id)
            .Select(p => new
            {
                Product = p,
                Tiers = p.Tiers.Where(t => t.Role == null || t.Role == CommerceRole.Customer).ToArray()
            })
            .ToOffsetPageAsync(page, size, token);

        List<CustomerUpdate> updates = [];
        foreach (var item in items)
        {
            Product product = item.Product;
            VisibleSeller seller = sellers[(product.BusinessId, product.SellerRole)];
            product.Tiers.AddRange(item.Tiers);
            BuyerPrice price = ProductPricing.Quote(
                product, CommerceRole.Customer, product.MinimumOrderQuantity, seller.IsNotVatRegistered, today);
            updates.Add(new CustomerUpdate(product.Id, product.Name, seller.Name, Ireland.Day(product.PublishedAtUtc!.Value),
                price.UnitPrice, product.Unit, price.VatLabel, price.Sale ? product.SaleUntil : null));
        }
        return new CustomerNewsPage(updates, more);
    }
}
