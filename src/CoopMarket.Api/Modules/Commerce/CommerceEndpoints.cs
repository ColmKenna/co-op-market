using System.Security.Claims;
using CoopMarket.Api.Auth;
using CoopMarket.Api.Modules.Catalogue;
using CoopMarket.Api.Modules.Commerce.Data;
using CoopMarket.Api.Modules.Members;
using CoopMarket.Api.Pagination;

namespace CoopMarket.Api.Modules.Commerce;

internal static class CommerceEndpoints
{
    public static void MapCommerceEndpoints(this IEndpointRouteBuilder app)
    {
        RouteGroupBuilder commerce = app.MapGroup("/api/v1/commerce")
            .RequireAuthorization(CoopMarketAuthPolicies.ApiScopePolicy)
            .WithTags(CommerceModule.Name);

        commerce.MapGet("/me", GetAsync).WithMetadata(new ValidateCommerceRoleHeader());
        commerce.MapPut("/me/roles", SaveRolesAsync).WithMetadata(new ValidateCommerceRoleHeader());
        commerce.MapPut("/me/business", SaveBusinessAsync).RequireCommerceRole(CommerceRole.Wholesaler, CommerceRole.Retailer);
        commerce.MapGet("/me/business/changes", GetBusinessChangesAsync).RequireCommerceRole(CommerceRole.Wholesaler, CommerceRole.Retailer);
        commerce.MapGet("/wholesalers", SearchWholesalersAsync).RequireCommerceRole(CommerceRole.Salesperson);
        commerce.MapGet("/me/wholesalers", GetSalespersonAffiliationsAsync).RequireCommerceRole(CommerceRole.Salesperson);
        commerce.MapGet("/me/affiliations", GetWholesalerAffiliationsAsync).RequireCommerceRole(CommerceRole.Wholesaler);
        commerce.MapPut("/affiliations/{id:guid}", RequestAffiliationAsync).RequireCommerceRole(CommerceRole.Salesperson);
        commerce.MapPost("/affiliations/{id:guid}/decision", DecideAffiliationAsync).RequireCommerceRole(CommerceRole.Wholesaler);
        commerce.MapPost("/affiliations/{id:guid}/ending", EndAffiliationAsync)
            .RequireCommerceRole(CommerceRole.Wholesaler, CommerceRole.Salesperson);
    }

    private static async Task<IResult> GetAsync(
        ClaimsPrincipal user, IMemberDirectory members, CommerceProfiles commerce, CancellationToken cancellationToken)
    {
        if (await members.FindAsync(user, cancellationToken) is not { } member)
            return Results.Forbid();

        return Results.Ok(CommerceProfileResponse.From(await commerce.GetAsync(member.Id, cancellationToken)));
    }

    private static async Task<IResult> SaveRolesAsync(
        SaveRolesRequest request, ClaimsPrincipal user, IMemberDirectory members, CommerceProfiles commerce,
        CancellationToken cancellationToken)
    {
        if (await members.FindAsync(user, cancellationToken) is not { } member)
            return Results.Forbid();

        Dictionary<string, string[]> errors = ParseRolesRequest(request, out List<CommerceRole> roles, out CommerceRole? defaultRole);
        if (errors.Count > 0)
            return Results.ValidationProblem(errors);

        CommerceSaveResult<CommerceProfileSnapshot> result =
            await commerce.SaveRolesAsync(member.Id, roles, defaultRole, cancellationToken);
        return result.Errors is not null
            ? Results.ValidationProblem(result.Errors)
            : Results.Ok(CommerceProfileResponse.From(result.Value!));
    }

    private static async Task<IResult> SaveBusinessAsync(
        SaveBusinessRequest request, ClaimsPrincipal user, IMemberDirectory members, CommerceProfiles commerce, ICatalogueDirectory catalogue,
        CancellationToken cancellationToken)
    {
        if (await members.FindAsync(user, cancellationToken) is not { } member)
            return Results.Forbid();

        var input = new BusinessProfileInput(
            request.Name,
            request.ContactEmail,
            request.IsNotVatRegistered,
            request.VatNumber,
            request.AddressLine1,
            request.AddressLine2,
            request.Place,
            request.Postcode,
            request.Phone);
        CommerceSaveResult<BusinessProfileSnapshot> result =
            await commerce.SaveBusinessAsync(member.Id, input, cancellationToken);
        if (result.IsForbidden)
            return Results.Forbid();
        if (result.Errors is not null)
            return Results.ValidationProblem(result.Errors);

        // Repeat on a retried save if publication was interrupted after Commerce committed.
        if (result.Value!.IsComplete)
            await catalogue.CompleteProfileAsync(result.Value.Id, cancellationToken);
        return Results.Ok(BusinessProfileResponse.From(result.Value));
    }

    private static async Task<IResult> GetBusinessChangesAsync(
        ClaimsPrincipal user, IMemberDirectory members, CommerceProfiles commerce, CancellationToken cancellationToken)
    {
        if (await members.FindAsync(user, cancellationToken) is not { } member)
            return Results.Forbid();

        IReadOnlyList<BusinessChangeSnapshot>? changes = await commerce.GetBusinessChangesAsync(member.Id, cancellationToken);
        if (changes is null)
            return Results.Forbid();

        return Results.Ok(changes.Select(BusinessChangeResponse.From).ToArray());
    }

    private static async Task<IResult> SearchWholesalersAsync(
        string? query, int? page, ClaimsPrincipal user, IMemberDirectory members, Affiliations affiliations,
        CancellationToken cancellationToken)
    {
        var errors = new Dictionary<string, string[]>();
        PageNumberValidation.AddErrorIfInvalid(page, errors);
        if ((query?.Trim().Length ?? 0) > Affiliations.QueryMaxLength)
            errors["query"] = [$"Enter a search of up to {Affiliations.QueryMaxLength} characters."];
        if (errors.Count > 0)
            return Results.ValidationProblem(errors);

        if (await members.FindAsync(user, cancellationToken) is not { } member)
            return Results.Forbid();

        (IReadOnlyList<WholesalerDirectoryItem> wholesalers, bool hasMore) =
            await affiliations.FindWholesalersAsync(member.Id, query, page ?? 1, cancellationToken);
        return Results.Ok(new WholesalerSearchResponse(wholesalers, hasMore));
    }

    private static async Task<IResult> GetSalespersonAffiliationsAsync(
        int? activePage, int? pendingPage, ClaimsPrincipal user, IMemberDirectory members, Affiliations affiliations, CancellationToken cancellationToken)
    {
        if (await members.FindAsync(user, cancellationToken) is not { } member)
            return Results.Forbid();

        if ((PageNumberValidation.Validate(activePage) ?? PageNumberValidation.Validate(pendingPage)) is { } invalid)
            return invalid;
        return Results.Ok(await affiliations.GetForSalespersonAsync(member.Id, cancellationToken, activePage ?? 1, pendingPage ?? 1));
    }

    private static async Task<IResult> GetWholesalerAffiliationsAsync(
        int? activePage, int? pendingPage, ClaimsPrincipal user, IMemberDirectory members, Affiliations affiliations, CancellationToken cancellationToken)
    {
        if (await members.FindAsync(user, cancellationToken) is not { } member)
            return Results.Forbid();

        if ((PageNumberValidation.Validate(activePage) ?? PageNumberValidation.Validate(pendingPage)) is { } invalid)
            return invalid;
        return Results.Ok(await affiliations.GetForWholesalerAsync(member.Id, cancellationToken, activePage ?? 1, pendingPage ?? 1));
    }

    private static async Task<IResult> RequestAffiliationAsync(
        Guid id, RequestAffiliationRequest request, ClaimsPrincipal user, IMemberDirectory members,
        Affiliations affiliations, CancellationToken cancellationToken)
    {
        if (await members.FindAsync(user, cancellationToken) is not { } member)
            return Results.Forbid();

        return MapAffiliationOutcome(await affiliations.RequestAsync(
            id, member.Id, request.BusinessId, request.Note, cancellationToken));
    }

    private static async Task<IResult> DecideAffiliationAsync(
        Guid id, DecideAffiliationRequest request, ClaimsPrincipal user, IMemberDirectory members,
        Affiliations affiliations, CancellationToken cancellationToken)
    {
        if (request.Accept is not { } accept)
            return Results.ValidationProblem(new Dictionary<string, string[]>
            {
                ["accept"] = ["Choose whether to accept or decline."]
            });
        if (await members.FindAsync(user, cancellationToken) is not { } member)
            return Results.Forbid();

        return MapAffiliationOutcome(await affiliations.DecideAsync(id, member.Id, accept, cancellationToken));
    }

    private static async Task<IResult> EndAffiliationAsync(
        Guid id, HttpContext context, IMemberDirectory members, Affiliations affiliations,
        CancellationToken cancellationToken)
    {
        if (await members.FindAsync(context.User, cancellationToken) is not { } member
            || context.GetActiveCommerceRole() is not { } activeRole)
            return Results.Forbid();

        return MapAffiliationOutcome(await affiliations.EndAsync(id, member.Id, activeRole, cancellationToken));
    }

    private static IResult MapAffiliationOutcome(AffiliationOutcome outcome) => outcome.Kind switch
    {
        AffiliationOutcomeKind.Ok => Results.NoContent(),
        AffiliationOutcomeKind.Invalid => Results.ValidationProblem(outcome.Errors!),
        AffiliationOutcomeKind.NotFound => Results.NotFound(),
        AffiliationOutcomeKind.Forbidden => Results.Forbid(),
        AffiliationOutcomeKind.Conflict => Results.Conflict(),
        _ => throw new InvalidOperationException($"Unexpected affiliation outcome: {outcome.Kind}")
    };

    private static Dictionary<string, string[]> ParseRolesRequest(
        SaveRolesRequest request, out List<CommerceRole> roles, out CommerceRole? defaultRole)
    {
        var errors = new Dictionary<string, string[]>();
        roles = [];
        defaultRole = null;

        if (request.Roles is null || request.Roles.Length == 0)
        {
            errors["roles"] = ["Choose at least one role."];
        }
        else
        {
            foreach (string? raw in request.Roles)
            {
                if (!TryParseRole(raw, out CommerceRole parsed))
                {
                    errors["roles"] = ["Choose valid marketplace roles."];
                    break;
                }

                roles.Add(parsed);
            }
        }

        if (!string.IsNullOrWhiteSpace(request.DefaultRole))
        {
            if (TryParseRole(request.DefaultRole, out CommerceRole parsedDefault))
                defaultRole = parsedDefault;
            else
                errors["defaultRole"] = ["Choose which role to start in."];
        }

        return errors;
    }

    internal static bool TryParseRole(string? raw, out CommerceRole role)
    {
        role = default;
        if (string.IsNullOrWhiteSpace(raw))
            return false;

        string trimmed = raw.Trim();
        // Reject numeric strings so only named roles are accepted.
        if (trimmed.All(char.IsDigit))
            return false;

        return Enum.TryParse(trimmed, ignoreCase: true, out role) && Enum.IsDefined(role);
    }
}

internal sealed record SaveRolesRequest(string[]? Roles, string? DefaultRole);

internal sealed record SaveBusinessRequest(
    string? Name, string? ContactEmail, bool IsNotVatRegistered, string? VatNumber,
    string? AddressLine1, string? AddressLine2, string? Place, string? Postcode, string? Phone);

internal sealed record BusinessProfileResponse(
    Guid Id, string Name, string ContactEmail, bool IsNotVatRegistered, string? VatNumber,
    string AddressLine1, string? AddressLine2, string Place, string? Postcode,
    bool IsComplete, IReadOnlyList<string> MissingFields, DateTimeOffset CreatedAtUtc, DateTimeOffset UpdatedAtUtc,
    string? Phone)
{
    public static BusinessProfileResponse From(BusinessProfileSnapshot snapshot) =>
        new(
            snapshot.Id,
            snapshot.Name,
            snapshot.ContactEmail,
            snapshot.IsNotVatRegistered,
            snapshot.VatNumber,
            snapshot.AddressLine1,
            snapshot.AddressLine2,
            snapshot.Place,
            snapshot.Postcode,
            snapshot.IsComplete,
            snapshot.MissingFields,
            snapshot.CreatedAtUtc,
            snapshot.UpdatedAtUtc,
            snapshot.Phone);
}

internal sealed record BusinessChangeResponse(
    Guid Id, DateTimeOffset ChangedAtUtc, string ChangedFields, string Name, string ContactEmail,
    bool IsNotVatRegistered, string? VatNumber, string AddressLine1, string? AddressLine2,
    string Place, string? Postcode, bool IsComplete, string? Phone)
{
    public static BusinessChangeResponse From(BusinessChangeSnapshot snapshot) =>
        new(
            snapshot.Id,
            snapshot.ChangedAtUtc,
            snapshot.ChangedFields,
            snapshot.Name,
            snapshot.ContactEmail,
            snapshot.IsNotVatRegistered,
            snapshot.VatNumber,
            snapshot.AddressLine1,
            snapshot.AddressLine2,
            snapshot.Place,
            snapshot.Postcode,
            snapshot.IsComplete,
            snapshot.Phone);
}

internal sealed record CommerceProfileResponse(
    Guid MemberId, IReadOnlyList<CommerceRole> Roles, CommerceRole? DefaultRole, bool NeedsBusinessProfile,
    BusinessProfileResponse? Business)
{
    public static CommerceProfileResponse From(CommerceProfileSnapshot snapshot) =>
        new(
            snapshot.MemberId,
            snapshot.Roles,
            snapshot.DefaultRole,
            snapshot.NeedsBusinessProfile,
            snapshot.Business is null ? null : BusinessProfileResponse.From(snapshot.Business));
}

internal sealed record RequestAffiliationRequest(Guid BusinessId, string? Note);

internal sealed record DecideAffiliationRequest(bool? Accept);

internal sealed record WholesalerSearchResponse(IReadOnlyList<WholesalerDirectoryItem> Wholesalers, bool HasMore);
