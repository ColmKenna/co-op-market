using CoopMarket.Api.Auth;
using CoopMarket.Api.Modules.Commerce.Data;
using CoopMarket.Api.Modules.Members;
using Microsoft.AspNetCore.Authentication;

namespace CoopMarket.Api.Modules.Commerce;

/// <summary>Marks an endpoint as requiring the member's currently active marketplace role.</summary>
internal sealed class RequiredCommerceRoles(params CommerceRole[] roles)
{
    public IReadOnlyList<CommerceRole> Roles { get; } = roles;
}

/// <summary>Validate a supplied role while allowing members without a role to set one up.</summary>
internal sealed class ValidateCommerceRoleHeader;

/// <summary>
///     Checks that any <c>X-Active-Role</c> header belongs to the signed-in member, and enforces
///     <see cref="RequiredCommerceRoles" /> against the active role (falling back to the member's default role when the
///     header is omitted). Every refusal triggers <c>ForbidAsync</c>, which logs it permanently.
/// </summary>
internal static class CommerceRoleGate
{
    public const string ActiveRoleHeader = "X-Active-Role";

    private static readonly object ActiveRoleItemKey = new();

    public static TBuilder RequireCommerceRole<TBuilder>(this TBuilder endpoint, params CommerceRole[] roles)
        where TBuilder : IEndpointConventionBuilder =>
        endpoint.WithMetadata(new RequiredCommerceRoles(roles));

    public static CommerceRole? GetActiveCommerceRole(this HttpContext context) =>
        context.Items.TryGetValue(ActiveRoleItemKey, out object? value) && value is CommerceRole role
            ? role
            : null;

    public static void UseCommerceRoleGate(this IApplicationBuilder app) =>
        app.Use(async (context, next) =>
        {
            if (!context.User.TryGetAccountId(out _))
            {
                await next(context);
                return;
            }

            string? rawHeader = context.Request.Headers[ActiveRoleHeader].FirstOrDefault();
            RequiredCommerceRoles? required = context.GetEndpoint()?.Metadata.GetMetadata<RequiredCommerceRoles>();

            if (required is null && (string.IsNullOrWhiteSpace(rawHeader) ||
                context.GetEndpoint()?.Metadata.GetMetadata<ValidateCommerceRoleHeader>() is null))
            {
                await next(context);
                return;
            }

            if (await context.RequestServices.GetRequiredService<IMemberDirectory>()
                    .FindAsync(context.User, context.RequestAborted) is not { } member)
            {
                await context.ForbidAsync();
                return;
            }

            HeldRoles held = await context.RequestServices.GetRequiredService<ICommerceDirectory>()
                .GetHeldRolesAsync(member.Id, context.RequestAborted);

            CommerceRole activeRole;
            if (!string.IsNullOrWhiteSpace(rawHeader))
            {
                if (!CommerceEndpoints.TryParseRole(rawHeader, out CommerceRole parsed) || !held.Roles.Contains(parsed))
                {
                    await context.ForbidAsync();
                    return;
                }

                activeRole = parsed;
            }
            else
            {
                if (held.DefaultRole is not { } fallback)
                {
                    await context.ForbidAsync();
                    return;
                }

                activeRole = fallback;
            }

            context.Items[ActiveRoleItemKey] = activeRole;

            if (required is not null && !required.Roles.Contains(activeRole))
            {
                await context.ForbidAsync();
                return;
            }

            await next(context);
        });
}
