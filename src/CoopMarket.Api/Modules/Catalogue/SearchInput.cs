namespace CoopMarket.Api.Modules.Catalogue;

internal sealed record SearchInput(string? Q, decimal? Min, decimal? Max, int? Moq, int? Rating, Guid? Category,
    string? Seller, string? Stock, string? County, string? Sort, int? Number, Guid[]? Business = null)
{
    private static readonly string[] ValidSellers = ["Wholesaler", "Retailer"];
    private static readonly string[] ValidStockValues = ["available", "out"];
    private static readonly string[] ValidSorts = ["relevance", "price", "highest", "rating", "newest"];

    public Dictionary<string, string[]> ValidationErrors()
    {
        Dictionary<string, string[]> errors = [];
        if (Q?.Length > 160)
            errors["q"] = ["Shorten your search to 160 characters or fewer."];
        CheckPrices(errors);
        CheckFilters(errors);
        if (Number is < 1 or > 1_000_000)
            errors["number"] = ["Choose a page from 1 to 1,000,000."];
        return errors;
    }

    private void CheckPrices(Dictionary<string, string[]> errors)
    {
        if (Min < 0)
            errors["min"] = ["Enter a minimum price of €0 or more."];
        if (Max < 0)
            errors["max"] = ["Enter a maximum price of €0 or more."];
        if (Min > Max && Max >= 0)
        {
            errors["min"] = ["Enter a minimum price no higher than the maximum price."];
            errors["max"] = ["Enter a maximum price at least as high as the minimum price."];
        }
    }

    private void CheckFilters(Dictionary<string, string[]> errors)
    {
        if (Moq < 1)
            errors["moq"] = ["Enter a whole number of 1 or more."];
        if (Rating is < 1 or > 5)
            errors["rating"] = ["Choose a rating from 1 to 5 stars."];
        if (Seller is not null && !ValidSellers.Contains(Seller))
            errors["seller"] = ["Choose Wholesaler, Retailer or All sellers."];
        if (Stock is not null && !ValidStockValues.Contains(Stock))
            errors["stock"] = ["Choose In stock, Out of stock or Any stock status."];
        if (County is not null && County != "collection" && !DeliveryEndpoints.Counties.Contains(County))
            errors["county"] = ["Choose a listed county, Collection or Any region."];
        if (Sort is not null && !ValidSorts.Contains(Sort))
            errors["sort"] = ["Choose a sort order from the list."];
    }
}
