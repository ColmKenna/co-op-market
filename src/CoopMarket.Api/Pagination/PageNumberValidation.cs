namespace CoopMarket.Api.Pagination;

internal static class PageNumberValidation
{
    public const int MaxPage = 1000;

    public static IResult? Validate(int? page)
    {
        if (page is < 1 or > MaxPage)
            return Results.ValidationProblem(new Dictionary<string, string[]>
            {
                ["page"] = [$"Choose a page from 1 to {MaxPage}."]
            });

        return null;
    }

    public static void AddErrorIfInvalid(int? page, IDictionary<string, string[]> errors)
    {
        ArgumentNullException.ThrowIfNull(errors);
        if (page is < 1 or > MaxPage)
            errors["page"] = [$"Choose a page from 1 to {MaxPage}."];
    }
}
