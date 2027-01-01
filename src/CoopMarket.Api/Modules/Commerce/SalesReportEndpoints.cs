using System.Security.Claims;
using CoopMarket.Api.Auth;
using CoopMarket.Api.Modules.Commerce.Data;
using CoopMarket.Api.Modules.Members;

namespace CoopMarket.Api.Modules.Commerce;

internal static class SalesReportEndpoints
{
    public static void MapSalesReportEndpoints(this IEndpointRouteBuilder app)
    {
        RouteGroupBuilder group = app.MapGroup("/api/v1/commerce/reports/sales-team")
            .RequireAuthorization(CoopMarketAuthPolicies.ApiScopePolicy)
            .RequireCommerceRole(CommerceRole.Wholesaler)
            .WithTags(CommerceModule.Name);

        group.MapGet("/", GetTeamReportAsync);
        group.MapGet("/export", ExportCsvAsync);
        group.MapGet("/{salespersonId:guid}", GetSalespersonReportAsync);
        group.MapPost("/{salespersonId:guid}/coaching-notes", AddCoachingNoteAsync);

        RouteGroupBuilder oot = app.MapGroup("/api/v1/commerce/reports/out-of-territory")
            .RequireAuthorization(CoopMarketAuthPolicies.ApiScopePolicy)
            .RequireCommerceRole(CommerceRole.Wholesaler)
            .WithTags(CommerceModule.Name);

        oot.MapGet("/", GetOutOfTerritoryAsync);
        oot.MapGet("/export", ExportOutOfTerritoryAsync);
    }

    private static async Task<IResult> GetTeamReportAsync(
        DateOnly? from, DateOnly? to, ClaimsPrincipal user, IMemberDirectory members, SalesReports reports, CancellationToken token)
    {
        if (await members.FindAsync(user, token) is not { } member)
            return Results.Forbid();

        return await reports.GetTeamReportAsync(member.Id, from, to, token);
    }

    private static async Task<IResult> ExportCsvAsync(
        DateOnly? from, DateOnly? to, ClaimsPrincipal user, IMemberDirectory members, SalesReports reports, CancellationToken token)
    {
        if (await members.FindAsync(user, token) is not { } member)
            return Results.Forbid();

        return await reports.ExportCsvAsync(member.Id, from, to, token);
    }

    private static async Task<IResult> GetSalespersonReportAsync(
        Guid salespersonId, DateOnly? from, DateOnly? to, ClaimsPrincipal user, IMemberDirectory members, SalesReports reports, CancellationToken token)
    {
        if (await members.FindAsync(user, token) is not { } member)
            return Results.Forbid();

        return await reports.GetSalespersonReportAsync(member.Id, salespersonId, from, to, token);
    }

    private static async Task<IResult> AddCoachingNoteAsync(
        Guid salespersonId, AddCoachingNoteInput input, ClaimsPrincipal user, IMemberDirectory members, SalesReports reports, CancellationToken token)
    {
        if (await members.FindAsync(user, token) is not { } member)
            return Results.Forbid();

        return await reports.AddCoachingNoteAsync(member.Id, salespersonId, input, token);
    }

    private static async Task<IResult> GetOutOfTerritoryAsync(
        DateOnly? from, DateOnly? to, ClaimsPrincipal user, IMemberDirectory members, SalesReports reports, CancellationToken token)
    {
        if (await members.FindAsync(user, token) is not { } member)
            return Results.Forbid();

        return await reports.GetOutOfTerritoryReportAsync(member.Id, from, to, token);
    }

    private static async Task<IResult> ExportOutOfTerritoryAsync(
        DateOnly? from, DateOnly? to, ClaimsPrincipal user, IMemberDirectory members, SalesReports reports, CancellationToken token)
    {
        if (await members.FindAsync(user, token) is not { } member)
            return Results.Forbid();

        return await reports.ExportOutOfTerritoryCsvAsync(member.Id, from, to, token);
    }
}
