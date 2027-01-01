using CoopMarket.Api.Modules.Catalogue;
using System.Security.Claims;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Authorization;
using CoopMarket.Api.Auth;
using CoopMarket.Api.Email;
using CoopMarket.Api.Modules.Alerts;
using CoopMarket.Api.Modules.Commerce;
using CoopMarket.Api.Modules.Exchanges;
using CoopMarket.Api.Modules.Members;
using CoopMarket.Api.Modules.Members.DataExport;
using CoopMarket.Api.Modules.Moderation;
using CoopMarket.Api.Modules.Ordering;
using CoopMarket.Api.Modules.Sharing;
using CoopMarket.Api.Photos;
using CoopMarket.Api.Places;
using CoopMarket.Modules.Refusals;

WebApplicationBuilder builder = WebApplication.CreateBuilder(args);

builder.AddServiceDefaults();

builder.Services.AddSingleton(TimeProvider.System);
builder.Services.AddProblemDetails();
builder.Services.AddOpenApi();

string authority = builder.Configuration["Auth:Authority"] ?? "https://localhost:7201";

builder.Services
    .AddAuthentication(JwtBearerDefaults.AuthenticationScheme)
    .AddJwtBearer(options =>
    {
        options.Authority = authority;
        options.MapInboundClaims = false;
        options.TokenValidationParameters.ValidAudiences = ["api-resource"];
        options.TokenValidationParameters.NameClaimType = "name";
        options.TokenValidationParameters.RoleClaimType = "role";
    });

builder.Services.AddAuthorization(options =>
{
    options.FallbackPolicy = new AuthorizationPolicyBuilder()
        .RequireAuthenticatedUser()
        .Build();

    options.AddPolicy(CoopMarketAuthPolicies.ApiScopePolicy, policy =>
        policy
            .RequireAuthenticatedUser()
            .RequireAssertion(context => CoopMarketAuthPolicies.HasRequiredScope(context.User)));

    options.AddPolicy(CoopMarketAuthPolicies.AdminApiScopePolicy, policy =>
        policy
            .RequireAuthenticatedUser()
            .RequireRole(CoopMarketAuthPolicies.SysAdminRole)
            .RequireAssertion(context => CoopMarketAuthPolicies.HasRequiredScope(context.User)));

    options.AddPolicy(CoopMarketAuthPolicies.ModeratorPolicy, policy =>
        policy
            .RequireAuthenticatedUser()
            .RequireRole(CoopMarketAuthPolicies.ModeratorRole, CoopMarketAuthPolicies.SysAdminRole)
            .RequireAssertion(context => CoopMarketAuthPolicies.HasRequiredScope(context.User)));
});

builder.Services.AddSingleton<PlaceDirectory>();
builder.Services.AddPhotoCleaner();
builder.AddApiEmail();
builder.AddMembersModule(authority);
builder.AddSharingModule();
builder.AddExchangesModule();
builder.AddAlertsModule();
builder.AddModerationModule();
builder.AddCommerceModule();
builder.AddCatalogueModule();
builder.AddOrderingModule();
builder.AddRefusalLog();

WebApplication app = builder.Build();

app.UseExceptionHandler();

app.UseDefaultSecurityHeaders(includeFrameOptions: false);

app.UseHttpsRedirection();
app.UseAuthentication();
app.UseAuthorization();
app.UseSuspensionGate();
app.UseCommerceRoleGate();

if (app.Environment.IsDevelopment())
    app.MapOpenApi().AllowAnonymous();

app.MapGet("/api/v1/info", (TimeProvider timeProvider) => Results.Ok(new
    {
        service = "CoopMarket.Api",
        architecture = "modular-monolith",
        modules = new[] { MembersModule.Name, SharingModule.Name, ExchangesModule.Name, AlertsModule.Name, ModerationModule.Name, CommerceModule.Name, CatalogueModule.Name, OrderingModule.Name },
        serverTimeUtc = timeProvider.GetUtcNow()
    }))
    .AllowAnonymous()
    .WithTags("Platform");

app.MapGet("/api/v1/me", (ClaimsPrincipal user) =>
    {
        string? sub = user.FindFirstValue("sub") ?? user.FindFirstValue(ClaimTypes.NameIdentifier);
        string? name = user.FindFirstValue("name") ?? user.Identity?.Name;
        string[] roles = user.FindAll("role").Select(c => c.Value).Distinct(StringComparer.Ordinal).ToArray();
        string[] scopes = user.FindAll("scope")
            .SelectMany(c => c.Value.Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            .Distinct(StringComparer.Ordinal)
            .ToArray();

        return Results.Ok(new { sub, name, roles, scopes });
    })
    .RequireAuthorization(CoopMarketAuthPolicies.ApiScopePolicy)
    .WithTags("Platform");

app.MapPlacesEndpoints();
app.MapMembersEndpoints();
app.MapDataExportEndpoints();
app.MapVerificationEndpoints();
app.MapSuspensionEndpoints();
app.MapSharingEndpoints();
app.MapProjectEndpoints();
app.MapExchangesEndpoints();
app.MapConversationEndpoints();
app.MapLoanEndpoints();
app.MapPayoutEndpoints();
app.MapReviewEndpoints();
app.MapClaimEndpoints();
app.MapAlertsEndpoints();
app.MapReportEndpoints();
app.MapModerationEndpoints();
app.MapClaimCaseEndpoints();
app.MapRefundEndpoints();
app.MapCommerceEndpoints();
app.MapMeetingEndpoints();
app.MapPipelineEndpoints();
app.MapSalesReportEndpoints();
app.MapTerritoryEndpoints();
app.MapLocationEndpoints();
app.MapCatalogueEndpoints();
app.MapCartEndpoints();
app.MapCheckoutEndpoints();
app.MapOrderEndpoints();
app.MapPaymentEndpoints();
app.MapAftercareEndpoints();
app.MapRatingEndpoints();
app.MapCreditEndpoints();

app.MapDefaultEndpoints();

app.Run();

namespace CoopMarket.Api
{
    /// <summary>
    ///     Assembly marker type for <c>WebApplicationFactory&lt;CoopMarketApiEntryPoint&gt;</c>.
    /// </summary>
    public sealed class CoopMarketApiEntryPoint;
}
