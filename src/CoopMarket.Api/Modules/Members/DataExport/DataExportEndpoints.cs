using System.Net.Mime;
using System.Security.Claims;
using CoopMarket.Api.Auth;
using Microsoft.Net.Http.Headers;

namespace CoopMarket.Api.Modules.Members.DataExport;

internal static class DataExportEndpoints
{
    public static void MapDataExportEndpoints(this IEndpointRouteBuilder app) =>
        // A suspension doesn't take away the right to a copy.
        app.MapPost("/api/v1/members/me/export", ExportAsync)
            .RequireAuthorization(CoopMarketAuthPolicies.ApiScopePolicy)
            .WithTags(MembersModule.Name)
            .AllowWhileSuspended();

    /// <summary>Sends whoever asks a copy of their own data. The answer is 409 while another copy is being made for them.</summary>
    private static async Task<IResult> ExportAsync(
        ClaimsPrincipal user, HttpContext context, IMemberDirectory members, DataExporter exporter, ExportTurns turns,
        TimeProvider clock, CancellationToken cancellationToken)
    {
        if (user.FindFirstValue("sub") is not { Length: > 0 } accountId)
            return Results.Forbid();
        if (FreshSignIn.Require(user, context, clock) is { } signInAgain)
            return signInAgain;
        if (await members.FindByAccountAsync(accountId, cancellationToken) is not { } member)
            return Results.NotFound();

        using IDisposable? turn = turns.TryStart(member.Id);
        if (turn is null)
            return Results.Conflict();

        PreparedExport export = await exporter.PrepareAsync(new ExportedMember(member.Id, accountId), cancellationToken);
        context.Response.ContentType = MediaTypeNames.Application.Zip;
        context.Response.Headers.CacheControl = "no-store";
        context.Response.Headers.ContentDisposition = new ContentDispositionHeaderValue("attachment") { FileName = export.FileName }.ToString();
        // If a photo can't be read now, the connection breaks off, and the browser says that the download failed.
        await export.WriteAsync(context.Response.Body, cancellationToken);
        return Results.Empty;
    }
}
