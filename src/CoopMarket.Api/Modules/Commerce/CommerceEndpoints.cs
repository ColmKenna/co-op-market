using System.Security.Claims;
using CoopMarket.Api.Auth;
using CoopMarket.Api.Modules.Commerce.Data;
using CoopMarket.Api.Modules.Members;

namespace CoopMarket.Api.Modules.Commerce;

internal static class CommerceEndpoints
{
    public static void MapCommerceEndpoints(this IEndpointRouteBuilder app)
    {
        RouteGroupBuilder commerce = app.MapGroup("/api/v1/commerce")
            .RequireAuthorization(CoopMarketAuthPolicies.ApiScopePolicy)
            .WithTags(CommerceModule.Name);

        commerce.MapGet("/me", GetAsync);
        commerce.MapPut("/me/roles", SaveRolesAsync);
        commerce.MapPut("/me/business", SaveBusinessAsync).RequireCommerceRole(CommerceRole.Wholesaler, CommerceRole.Retailer);
        commerce.MapGet("/me/business/changes", GetBusinessChangesAsync).RequireCommerceRole(CommerceRole.Wholesaler, CommerceRole.Retailer);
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
        SaveBusinessRequest request, ClaimsPrincipal user, IMemberDirectory members, CommerceProfiles commerce,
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
            request.Postcode);
        CommerceSaveResult<BusinessProfileSnapshot> result =
            await commerce.SaveBusinessAsync(member.Id, input, cancellationToken);
        if (result.IsForbidden)
            return Results.Forbid();
        if (result.Errors is not null)
            return Results.ValidationProblem(result.Errors);

        return Results.Ok(BusinessProfileResponse.From(result.Value!));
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
    string? AddressLine1, string? AddressLine2, string? Place, string? Postcode);

internal sealed record BusinessProfileResponse(
    Guid Id, string Name, string ContactEmail, bool IsNotVatRegistered, string? VatNumber,
    string AddressLine1, string? AddressLine2, string Place, string? Postcode,
    bool IsComplete, IReadOnlyList<string> MissingFields, DateTimeOffset CreatedAtUtc, DateTimeOffset UpdatedAtUtc)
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
            snapshot.UpdatedAtUtc);
}

internal sealed record BusinessChangeResponse(
    Guid Id, DateTimeOffset ChangedAtUtc, string ChangedFields, string Name, string ContactEmail,
    bool IsNotVatRegistered, string? VatNumber, string AddressLine1, string? AddressLine2,
    string Place, string? Postcode, bool IsComplete)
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
            snapshot.IsComplete);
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
