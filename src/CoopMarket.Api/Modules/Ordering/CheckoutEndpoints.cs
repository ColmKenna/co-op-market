using CoopMarket.Api.Auth;
using CoopMarket.Api.Modules.Catalogue;
using CoopMarket.Api.Modules.Commerce;
using CoopMarket.Api.Modules.Commerce.Data;
using CoopMarket.Api.Modules.Members;
using CoopMarket.Api.Modules.Ordering.Data;
using CoopMarket.Api.Places;
using Microsoft.EntityFrameworkCore;

namespace CoopMarket.Api.Modules.Ordering;

internal static class CheckoutEndpoints
{
    public static void MapCheckoutEndpoints(this IEndpointRouteBuilder app)
    {
        RouteGroupBuilder group = app.MapGroup("/api/v1/checkout")
            .RequireAuthorization(CoopMarketAuthPolicies.ApiScopePolicy)
            .RequireCommerceRole(
                CommerceRole.Customer, CommerceRole.Retailer, CommerceRole.Wholesaler, CommerceRole.Salesperson)
            .WithTags(OrderingModule.Name);
        group.MapGet("/contact", FindContactAsync);
        group.MapPost("/review", ReviewAsync);
        group.MapPost("/", PlaceAsync);
    }

    /// <summary>What to fill in on the checkout page: what they saved last time, or else the address of their business.</summary>
    private static Task<IResult> FindContactAsync(
        bool? includeReview, HttpContext context, IMemberDirectory members, ICommerceDirectory commerce,
        OrderingDbContext db, Checkout checkout, CancellationToken token) =>
        CartEndpoints.AsBuyerAsync(context, members, async (member, role) =>
        {
            var saved = await db.SavedAddresses.AsNoTracking()
                .SingleOrDefaultAsync(address => address.MemberId == member && address.Role == role, token);
            VisibleSeller? own = null;
            if (saved is null && role is CommerceRole.Wholesaler or CommerceRole.Retailer &&
                await commerce.FindBusinessAsync(member, token) is { } business)
                own = (await commerce.VisibleSellersAsync([business.Id], token)).FirstOrDefault();

            ContactInput contact = Contact(saved, own);
            if (includeReview != true)
                return Results.Ok(new { Contact = contact, DeliveryEndpoints.Counties });

            string? county = DeliveryEndpoints.Counties.Contains(contact.County) ? contact.County : null;
            var review = await checkout.ReviewAsync(member, role, new ReviewInput(county, null), token,
                own?.Role == role ? own : null);
            return Results.Ok(new { Contact = contact, DeliveryEndpoints.Counties, Review = review });
        }, token);

    private static ContactInput Contact(SavedAddress? saved, VisibleSeller? own)
    {
        if (saved is not null)
            return new ContactInput(saved.Name, saved.Phone, saved.Line1, saved.Line2, saved.Town, saved.County, saved.Postcode);
        if (own is null)
            return new ContactInput(null, null, null, null, null, null, null);

        (string town, string? county) = Split(own.Place);
        return new ContactInput(own.Name, own.Phone, own.AddressLine1, own.AddressLine2, town, county, own.Postcode);
    }

    private static Task<IResult> ReviewAsync(
        ReviewInput input, HttpContext context, IMemberDirectory members, Checkout checkout, CancellationToken token) =>
        CartEndpoints.AsBuyerAsync(context, members, async (member, role) =>
            input.County is { } county && !DeliveryEndpoints.Counties.Contains(county)
                ? Results.BadRequest()
                : Results.Ok(await checkout.ReviewAsync(member, role, input, token)), token);

    private static Task<IResult> PlaceAsync(
        PlaceInput input, HttpContext context, IMemberDirectory members, Checkout checkout, TimeProvider clock,
        CancellationToken token) =>
        CartEndpoints.AsBuyerAsync(context, members, async (member, role) =>
        {
            if (input.CheckoutId == Guid.Empty || input.Contact is null)
                return Results.BadRequest();

            ContactInput contact = ContactRules.Clean(input.Contact);
            Dictionary<string, string[]> errors = ContactRules.Check(contact, needsAddress: false);
            string? reference = ContactRules.Clean(input.Reference);
            if (reference?.Length > Order.ReferenceLimit)
                errors["reference"] = [$"Use up to {Order.ReferenceLimit} characters."];
            DateOnly today = Ireland.Today(clock);
            if (input.WishedOn is { } day && (day < today || day > today.AddYears(1)))
                errors["wishedOn"] = ["Choose a day from today, and within a year."];
            if (errors.Count > 0)
            {
                // Return all corrections together, including missing address fields on an otherwise invalid form.
                if ((contact.Line1 is null || contact.Town is null || contact.County is null) &&
                    await checkout.NeedsDeliveryAsync(member, role, input.CollectFrom, token))
                    foreach (var error in ContactRules.Check(contact, needsAddress: true))
                        errors[error.Key] = error.Value;
                return Results.ValidationProblem(errors);
            }

            return await checkout.PlaceAsync(member, role, input with { Reference = reference }, contact, token) switch
            {
                PlaceResult.Placed => Results.NoContent(),
                PlaceResult.AddressRequired => Results.ValidationProblem(ContactRules.Check(contact, needsAddress: true)),
                _ => Results.Conflict()
            };
        }, token);

    /// <summary>Takes a place like "Cobh, Co. Cork" apart. Places in Northern Ireland don't name their county.</summary>
    internal static (string Town, string? County) Split(string place)
    {
        int at = place.LastIndexOf(", ", StringComparison.Ordinal);
        string? county = at < 0 ? null : place[(at + 2)..].Replace("Co. ", "", StringComparison.Ordinal);
        return county is not null && DeliveryEndpoints.Counties.Contains(county) ? (place[..at], county) : (place, null);
    }
}
