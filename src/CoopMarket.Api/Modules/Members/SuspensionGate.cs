using System.Security.Claims;
using Microsoft.AspNetCore.Authentication;

namespace CoopMarket.Api.Modules.Members;

/// <summary>Marks a change that a suspended member may still make.</summary>
internal sealed class AllowedWhileSuspended;

/// <summary>Marks a change that someone who is deleting their account may still make.</summary>
internal sealed class AllowedWhileLeaving;

/// <summary>
///     Refuses every change by a suspended member, or by one who is deleting their account, unless its endpoint says otherwise. A new endpoint is therefore closed
///     to them until someone decides that it shouldn't be.
/// </summary>
internal static class SuspensionGate
{
    public static TBuilder AllowWhileSuspended<TBuilder>(this TBuilder endpoint) where TBuilder : IEndpointConventionBuilder =>
        endpoint.WithMetadata(new AllowedWhileSuspended());

    public static TBuilder AllowWhileLeaving<TBuilder>(this TBuilder endpoint) where TBuilder : IEndpointConventionBuilder =>
        endpoint.WithMetadata(new AllowedWhileLeaving());

    public static void UseSuspensionGate(this IApplicationBuilder app) =>
        app.Use(async (context, next) =>
        {
            if (context.GetEndpoint() is { } endpoint && !IsRead(context.Request.Method) &&
                context.User.FindFirstValue("sub") is { Length: > 0 } accountId &&
                await IsRefusedAsync(context, endpoint, accountId))
            {
                await context.ForbidAsync();
                return;
            }

            await next(context);
        });

    private static async Task<bool> IsRefusedAsync(HttpContext context, Endpoint endpoint, string accountId)
    {
        bool checkLeaving = endpoint.Metadata.GetMetadata<AllowedWhileLeaving>() is null;
        bool checkSuspended = endpoint.Metadata.GetMetadata<AllowedWhileSuspended>() is null;
        if (!checkLeaving && !checkSuspended)
            return false;

        AccountStatus status = await context.RequestServices.GetRequiredService<MemberProfiles>()
            .GetAccountStatusAsync(accountId, context.RequestAborted);
        return (checkLeaving && status.IsLeaving) || (checkSuspended && status.Member is { IsSuspended: true });
    }

    private static bool IsRead(string method) => HttpMethods.IsGet(method) || HttpMethods.IsHead(method) || HttpMethods.IsOptions(method);
}
