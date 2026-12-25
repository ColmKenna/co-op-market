using Duende.AccessTokenManagement.OpenIdConnect;
using CoopMarket.Modules.Refusals;
using CoopMarket.Web.Services;
using CoopMarket.Web.Sessions;
using Microsoft.AspNetCore.Authorization;

WebApplicationBuilder builder = WebApplication.CreateBuilder(args);

builder.AddServiceDefaults();
builder.AddStaticAssetCompression();
builder.AddOidcClientAuthentication("coopmarket-web", "CoopMarket.Web.Auth", WebsiteSessions.ConfigureCookie);
builder.AddWebsiteSessions();
builder.AddRefusalLog();

builder.Services.AddSingleton<PlacesCache>();
builder.Services.AddHttpClient<CoopMarketApiClient>(client =>
{
    client.BaseAddress = new Uri("https+http://coopmarket-api");
})
.AddUserAccessTokenHandler();

builder.Services.AddScoped<MemberStanding>();

// A page is public only when it says so with [AllowAnonymous], so forgetting to mark one can't expose it.
builder.Services.AddAuthorizationBuilder()
    .SetFallbackPolicy(new AuthorizationPolicyBuilder().RequireAuthenticatedUser().Build());

builder.Services.AddRazorPages();

WebApplication app = builder.Build();

if (!app.Environment.IsDevelopment())
{
    app.UseExceptionHandler("/Error");
    app.UseHsts();
}

app.UseDefaultSecurityHeaders();

app.UseHttpsRedirection();
app.UseCompressedStaticAssets();

app.UseRouting();
app.UseAuthentication();
app.UseSessionRenewal();
app.UseAuthorization();

app.MapRazorPages();

// The browser never holds an access token, so the website fetches photos for it. A photo never changes.
app.MapGet("/listings/{id:guid}/photos/{photoId:guid}", async (
    Guid id, Guid photoId, CoopMarketApiClient api, HttpContext context, CancellationToken cancellationToken) =>
{
    if ((await api.GetPhotoAsync(id, photoId, cancellationToken)).Value is not { } photo)
        return Results.NotFound();

    context.Response.Headers.CacheControl = "private, max-age=86400";
    return Results.Bytes(photo, "image/jpeg");
}).AllowAnonymous();

// Evidence is never kept by the browser. The API records each view, and refuses everyone but administrators.
app.MapGet("/verifications/{id:guid}/pictures/{pictureId:guid}", async (
    Guid id, Guid pictureId, CoopMarketApiClient api, HttpContext context, CancellationToken cancellationToken) =>
{
    context.Response.Headers.CacheControl = "no-store";
    return (await api.GetEvidenceAsync(id, pictureId, cancellationToken)).Value is { } picture
        ? Results.Bytes(picture, "image/jpeg")
        : Results.NotFound();
});

// The API refuses everyone but the two members of the loan.
app.MapGet("/claims/{id:guid}/photos/{photoId:guid}", async (
    Guid id, Guid photoId, CoopMarketApiClient api, HttpContext context, CancellationToken cancellationToken) =>
{
    context.Response.Headers.CacheControl = "no-store";
    return (await api.GetClaimPhotoAsync(id, photoId, cancellationToken)).Value is { } photo
        ? Results.Bytes(photo, "image/jpeg")
        : Results.NotFound();
});

app.MapPost(BackChannelLogoutEndpoint.Path, BackChannelLogoutEndpoint.HandleAsync).AllowAnonymous();
app.MapDefaultEndpoints();

app.Run();

namespace CoopMarket.Web
{
    /// <summary>
    ///     Assembly marker type for <c>WebApplicationFactory&lt;CoopMarketWebEntryPoint&gt;</c>.
    /// </summary>
    public sealed class CoopMarketWebEntryPoint;
}
