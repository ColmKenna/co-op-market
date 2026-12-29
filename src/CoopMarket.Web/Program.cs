using System.Net;
using Duende.AccessTokenManagement.OpenIdConnect;
using CoopMarket.Modules.Refusals;
using CoopMarket.Web.Pages;
using CoopMarket.Web.Services;
using CoopMarket.Web.Sessions;
using Microsoft.AspNetCore.Authorization;
using Microsoft.Net.Http.Headers;

WebApplicationBuilder builder = WebApplication.CreateBuilder(args);

builder.AddServiceDefaults();
builder.AddStaticAssetCompression();
builder.AddOidcClientAuthentication("coopmarket-web", "CoopMarket.Web.Auth", WebsiteSessions.ConfigureCookie);
builder.AddWebsiteSessions();
builder.AddRefusalLog();

builder.Services.AddHttpContextAccessor();
builder.Services.AddSingleton<PlacesCache>();
builder.Services.AddSingleton<OwnProfileCache>();
builder.Services.AddSingleton<CommerceProfileCache>();
builder.Services.AddSingleton<RoleSessionCookie>();
builder.Services.AddScoped<ActiveCommerceSession>();
builder.Services.AddScoped<CartCount>();
builder.Services.AddTransient<ActiveRoleHeaderHandler>();
builder.Services.AddHttpClient<CoopMarketApiClient>(client =>
{
    client.BaseAddress = new Uri("https+http://coopmarket-api");
})
.AddUserAccessTokenHandler()
.AddHttpMessageHandler<ActiveRoleHeaderHandler>();

builder.Services.AddScoped<MemberStanding>();
builder.Services.AddScoped<MemberRequests>();
builder.Services.AddScoped<UnseenAlerts>();

// A page is public only when it says so with [AllowAnonymous], so forgetting to mark one can't expose it.
builder.Services.AddAuthorizationBuilder()
    .SetFallbackPolicy(new AuthorizationPolicyBuilder().RequireAuthenticatedUser().Build());

builder.Services.AddRazorPages(options =>
{
    options.Conventions.ConfigureFilter(new PausedAccountFilter());
    options.Conventions.ConfigureFilter(new UnseenAlertsPrefetchFilter());
});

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

// The browser never holds an access token, so the website streams photos for it. A photo never changes.
// A browser may still keep it for only a day, and shared caches not at all, because an owner or a moderator can remove it.
const string PhotoCacheControl = "private, max-age=86400";
app.MapGet("/listings/{id:guid}/photos/{photoId:guid}", async (
    Guid id, Guid photoId, CoopMarketApiClient api, HttpContext context, CancellationToken cancellationToken) =>
{
    var photo = await api.GetPhotoAsync(id, photoId, context.Request.Headers.IfNoneMatch, cancellationToken);
    return StreamPhoto(context, photoId, photo);
}).AllowAnonymous();

app.MapGet("/catalogue/products/{id:guid}/images/{imageId:guid}", async (
    Guid id, Guid imageId, CoopMarketApiClient api, HttpContext context, CancellationToken token) =>
{
    var photo = await api.CatalogueImageAsync(id, imageId, context.Request.Headers.IfNoneMatch, token);
    return StreamPhoto(context, imageId, photo);
}).RequireAuthorization();

app.MapGet("/products/{id:guid}/images/{imageId:guid}", async (
    Guid id, Guid imageId, CoopMarketApiClient api, HttpContext context, CancellationToken token) =>
{
    var photo = await api.ProductImageAsync(id, imageId, context.Request.Headers.IfNoneMatch, token);
    if (photo.Status == HttpStatusCode.Forbidden)
    {
        photo.Dispose();
        return Results.Forbid();
    }
    return StreamPhoto(context, imageId, photo);
}).RequireAuthorization();

static IResult StreamPhoto(HttpContext context, Guid photoId, StreamedResponse photo)
{
    if (photo.Status == HttpStatusCode.NotModified)
    {
        using (photo)
        {
            context.Response.Headers.CacheControl = string.IsNullOrWhiteSpace(photo.CacheControl)
                ? PhotoCacheControl
                : photo.CacheControl;
            context.Response.Headers.ETag = string.IsNullOrWhiteSpace(photo.ETag)
                ? $"\"{photoId:N}\""
                : photo.ETag;
            return Results.StatusCode(StatusCodes.Status304NotModified);
        }
    }

    if (photo.Status != HttpStatusCode.OK || photo.Content is null)
    {
        photo.Dispose();
        return Results.NotFound();
    }

    context.Response.RegisterForDispose(photo);
    context.Response.Headers.CacheControl = string.IsNullOrWhiteSpace(photo.CacheControl)
        ? PhotoCacheControl
        : photo.CacheControl;
    EntityTagHeaderValue etag = EntityTagHeaderValue.TryParse(photo.ETag, out EntityTagHeaderValue? parsed)
        ? parsed
        : new EntityTagHeaderValue($"\"{photoId:N}\"");
    return Results.Stream(photo.Content, photo.ContentType ?? "image/jpeg", entityTag: etag);
}

static IResult PrivatePhoto(HttpContext context, StreamedResponse photo)
{
    if (photo.Content is null)
    {
        photo.Dispose();
        return Results.NotFound();
    }

    context.Response.RegisterForDispose(photo);
    return Results.Stream(photo.Content, "image/jpeg");
}

// Evidence is never kept by the browser. The API records each view, and refuses everyone but administrators.
app.MapGet("/verifications/{id:guid}/pictures/{pictureId:guid}", async (
    Guid id, Guid pictureId, CoopMarketApiClient api, HttpContext context, CancellationToken cancellationToken) =>
{
    context.Response.Headers.CacheControl = "no-store";
    return PrivatePhoto(context, await api.GetEvidenceAsync(id, pictureId, cancellationToken));
});

// The API refuses everyone but the two members of the loan.
app.MapGet("/claims/{id:guid}/photos/{photoId:guid}", async (
    Guid id, Guid photoId, CoopMarketApiClient api, HttpContext context, CancellationToken cancellationToken) =>
{
    context.Response.Headers.CacheControl = "no-store";
    return PrivatePhoto(context, await api.GetClaimPhotoAsync(id, photoId, cancellationToken));
});

// Moderators have their own address, because a moderator can be a member of another claim.
app.MapGet("/moderation/claims/{id:guid}/photos/{photoId:guid}", async (
    Guid id, Guid photoId, CoopMarketApiClient api, HttpContext context, CancellationToken cancellationToken) =>
{
    context.Response.Headers.CacheControl = "no-store";
    return PrivatePhoto(context, await api.GetClaimCasePhotoAsync(id, photoId, cancellationToken));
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
