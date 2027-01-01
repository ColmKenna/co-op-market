using System.Security.Claims;
using CoopMarket.Api.Auth;
using CoopMarket.Api.Modules.Commerce.Data;
using CoopMarket.Api.Modules.Members;

namespace CoopMarket.Api.Modules.Commerce;

internal static class MeetingEndpoints
{
    public static void MapMeetingEndpoints(this IEndpointRouteBuilder app)
    {
        RouteGroupBuilder group = app.MapGroup("/api/v1/meetings")
            .RequireAuthorization(CoopMarketAuthPolicies.ApiScopePolicy)
            .WithTags(CommerceModule.Name);

        group.MapGet("/", ListAsync).RequireCommerceRole(CommerceRole.Salesperson, CommerceRole.Retailer);
        group.MapGet("/retailers", FindRetailersAsync).RequireCommerceRole(CommerceRole.Salesperson);
        group.MapGet("/wholesaler-products", ListWholesalerProductsAsync).RequireCommerceRole(CommerceRole.Salesperson);
        group.MapGet("/calendar", GetCalendarAsync).RequireCommerceRole(CommerceRole.Salesperson);
        group.MapPost("/blocked-time", CreateBlockedTimeAsync).RequireCommerceRole(CommerceRole.Salesperson);
        group.MapDelete("/blocked-time/{id:guid}", DeleteBlockedTimeAsync).RequireCommerceRole(CommerceRole.Salesperson);
        group.MapPost("/", SendAsync).RequireCommerceRole(CommerceRole.Salesperson);
        group.MapPost("/{id:guid}/cancel", CancelAsync).RequireCommerceRole(CommerceRole.Salesperson);
        group.MapPost("/{id:guid}/accept", AcceptAsync).RequireCommerceRole(CommerceRole.Retailer, CommerceRole.Salesperson);
        group.MapPost("/{id:guid}/decline", DeclineAsync).RequireCommerceRole(CommerceRole.Retailer);
        group.MapPost("/{id:guid}/reschedule", RescheduleAsync).RequireCommerceRole(CommerceRole.Retailer, CommerceRole.Salesperson);
        group.MapGet("/{id:guid}/log", GetLogAsync).RequireCommerceRole(CommerceRole.Salesperson);
        group.MapPut("/{id:guid}/log", SaveLogAsync).RequireCommerceRole(CommerceRole.Salesperson);
        group.MapGet("/{id:guid}/briefing", GetBriefingAsync).RequireCommerceRole(CommerceRole.Salesperson);
        group.MapPut("/{id:guid}/private-notes", SavePrivateNotesAsync).RequireCommerceRole(CommerceRole.Salesperson);
        group.MapGet("/outreach", ListOutreachAsync).RequireCommerceRole(CommerceRole.Salesperson, CommerceRole.Retailer);
        group.MapPost("/outreach", SendOutreachAsync).RequireCommerceRole(CommerceRole.Salesperson);
    }

    private static async Task<IResult> ListAsync(
        HttpContext context, IMemberDirectory members, Meetings meetings, CancellationToken token)
    {
        if (await members.FindAsync(context.User, token) is not { } member ||
            context.GetActiveCommerceRole() is not { } activeRole)
            return Results.Forbid();

        return Results.Ok(await meetings.ListAsync(member.Id, activeRole, token));
    }

    private static async Task<IResult> FindRetailersAsync(
        string? query, ClaimsPrincipal user, IMemberDirectory members, Meetings meetings, CancellationToken token)
    {
        if (await members.FindAsync(user, token) is not { } member)
            return Results.Forbid();

        return Results.Ok(new { Items = await meetings.FindRetailersAsync(member.Id, query, token) });
    }

    private static async Task<IResult> ListWholesalerProductsAsync(
        Guid businessId, ClaimsPrincipal user, IMemberDirectory members, Meetings meetings, CancellationToken token)
    {
        if (await members.FindAsync(user, token) is not { } member)
            return Results.Forbid();

        var (allowed, products) = await meetings.ListWholesalerProductsAsync(member.Id, businessId, token);
        return allowed ? Results.Ok(new { Items = products }) : Results.Forbid();
    }

    private static async Task<IResult> GetCalendarAsync(
        string? view, DateOnly? date, string? region, ClaimsPrincipal user, IMemberDirectory members, Meetings meetings, CancellationToken token)
    {
        if (await members.FindAsync(user, token) is not { } member)
            return Results.Forbid();

        return Results.Ok(await meetings.GetCalendarAsync(member.Id, view, date, region, token));
    }

    private static async Task<IResult> CreateBlockedTimeAsync(
        CreateBlockedTimeInput input, ClaimsPrincipal user, IMemberDirectory members, Meetings meetings, CancellationToken token)
    {
        if (await members.FindAsync(user, token) is not { } member)
            return Results.Forbid();

        return await meetings.CreateBlockedTimeAsync(member.Id, input, token);
    }

    private static async Task<IResult> DeleteBlockedTimeAsync(
        Guid id, ClaimsPrincipal user, IMemberDirectory members, Meetings meetings, CancellationToken token)
    {
        if (await members.FindAsync(user, token) is not { } member)
            return Results.Forbid();

        return await meetings.DeleteBlockedTimeAsync(id, member.Id, token);
    }

    private static async Task<IResult> SendAsync(
        SendMeetingRequestInput input, ClaimsPrincipal user, IMemberDirectory members, Meetings meetings, CancellationToken token)
    {
        if (await members.FindAsync(user, token) is not { } member)
            return Results.Forbid();

        return await meetings.SendAsync(member.Id, input, token);
    }

    private static async Task<IResult> CancelAsync(
        Guid id, CancelMeetingInput? input, ClaimsPrincipal user, IMemberDirectory members, Meetings meetings, CancellationToken token)
    {
        if (await members.FindAsync(user, token) is not { } member)
            return Results.Forbid();

        return await meetings.CancelAsync(id, member.Id, input, token);
    }

    private static async Task<IResult> AcceptAsync(
        Guid id, AcceptMeetingInput? input, HttpContext context, IMemberDirectory members, Meetings meetings, CancellationToken token)
    {
        if (await members.FindAsync(context.User, token) is not { } member ||
            context.GetActiveCommerceRole() is not { } activeRole)
            return Results.Forbid();

        return await meetings.AcceptAsync(id, member.Id, activeRole, input, token);
    }

    private static async Task<IResult> DeclineAsync(
        Guid id, DeclineMeetingInput? input, ClaimsPrincipal user, IMemberDirectory members, Meetings meetings, CancellationToken token)
    {
        if (await members.FindAsync(user, token) is not { } member)
            return Results.Forbid();

        return await meetings.DeclineAsync(id, member.Id, input, token);
    }

    private static async Task<IResult> RescheduleAsync(
        Guid id, RescheduleMeetingInput input, HttpContext context, IMemberDirectory members, Meetings meetings, CancellationToken token)
    {
        if (await members.FindAsync(context.User, token) is not { } member ||
            context.GetActiveCommerceRole() is not { } activeRole)
            return Results.Forbid();

        return await meetings.RescheduleAsync(id, member.Id, activeRole, input, token);
    }

    private static async Task<IResult> GetLogAsync(
        Guid id, ClaimsPrincipal user, IMemberDirectory members, Meetings meetings, CancellationToken token)
    {
        if (await members.FindAsync(user, token) is not { } member)
            return Results.Forbid();

        return await meetings.GetLogAsync(id, member.Id, token);
    }

    private static async Task<IResult> SaveLogAsync(
        Guid id, SavePostMeetingLogInput input, ClaimsPrincipal user, IMemberDirectory members, Meetings meetings, CancellationToken token)
    {
        if (await members.FindAsync(user, token) is not { } member)
            return Results.Forbid();

        return await meetings.SaveLogAsync(id, member.Id, input, token);
    }

    private static async Task<IResult> GetBriefingAsync(
        Guid id, ClaimsPrincipal user, IMemberDirectory members, Meetings meetings, CancellationToken token)
    {
        if (await members.FindAsync(user, token) is not { } member)
            return Results.Forbid();

        return await meetings.GetBriefingAsync(id, member.Id, token);
    }

    private static async Task<IResult> SavePrivateNotesAsync(
        Guid id, SavePrivateNotesInput input, ClaimsPrincipal user, IMemberDirectory members, Meetings meetings, CancellationToken token)
    {
        if (await members.FindAsync(user, token) is not { } member)
            return Results.Forbid();

        return await meetings.SavePrivateNotesAsync(id, member.Id, input, token);
    }

    private static async Task<IResult> ListOutreachAsync(
        HttpContext context, IMemberDirectory members, Meetings meetings, CancellationToken token)
    {
        if (await members.FindAsync(context.User, token) is not { } member ||
            context.GetActiveCommerceRole() is not { } activeRole)
            return Results.Forbid();

        return Results.Ok(new { Items = await meetings.ListOutreachAsync(member.Id, activeRole, token) });
    }

    private static async Task<IResult> SendOutreachAsync(
        SendProductOutreachInput input, ClaimsPrincipal user, IMemberDirectory members, Meetings meetings, CancellationToken token)
    {
        if (await members.FindAsync(user, token) is not { } member)
            return Results.Forbid();

        return await meetings.SendOutreachAsync(member.Id, input, token);
    }
}
