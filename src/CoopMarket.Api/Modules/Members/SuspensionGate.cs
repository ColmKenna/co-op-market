using System.Security.Claims;
using Microsoft.AspNetCore.Authentication;

namespace CoopMarket.Api.Modules.Members;

/// <summary>Marks a change that a suspended member may still make.</summary>
internal sealed class AllowedWhileSuspended;

/// <summary>
///     Refuses every change by a suspended member, unless its endpoint says otherwise. A new endpoint is therefore closed
///     to them until someone decides that it shouldn't be.
/// </summary>
internal static class SuspensionGate
{
    public static TBuilder AllowWhileSuspended<TBuilder>(this TBuilder endpoint) where TBuilder : IEndpointConventionBuilder =>
        endpoint.WithMetadata(new AllowedWhileSuspended());

    public static void UseSuspensionGate(this IApplicationBuilder app) =>
        app.Use(async (context, next) =>
        {
            if (context.GetEndpoint() is { } endpoint && !IsRead(context.Request.Method) &&
                endpoint.Metadata.GetMetadata<AllowedWhileSuspended>() is null &&
                context.User.FindFirstValue("sub") is { Length: > 0 } accountId &&
                await context.RequestServices.GetRequiredService<IMemberDirectory>()
                    .FindByAccountAsync(accountId, context.RequestAborted) is { IsSuspended: true })
            {
                await context.ForbidAsync();
                return;
            }

            await next(context);
        });

    private static bool IsRead(string method) => HttpMethods.IsGet(method) || HttpMethods.IsHead(method) || HttpMethods.IsOptions(method);
}
