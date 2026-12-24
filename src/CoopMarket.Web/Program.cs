using Duende.AccessTokenManagement.OpenIdConnect;
using CoopMarket.Web.Services;
using CoopMarket.Web.Sessions;

WebApplicationBuilder builder = WebApplication.CreateBuilder(args);

builder.AddServiceDefaults();
builder.AddStaticAssetCompression();
builder.AddOidcClientAuthentication("coopmarket-web", "CoopMarket.Web.Auth", WebsiteSessions.ConfigureCookie);
builder.AddWebsiteSessions();

builder.Services.AddHttpClient<CoopMarketApiClient>(client =>
{
    client.BaseAddress = new Uri("https+http://coopmarket-api");
})
.AddUserAccessTokenHandler();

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
app.MapPost(BackChannelLogoutEndpoint.Path, BackChannelLogoutEndpoint.HandleAsync);
app.MapDefaultEndpoints();

app.Run();

namespace CoopMarket.Web
{
    /// <summary>
    ///     Assembly marker type for <c>WebApplicationFactory&lt;CoopMarketWebEntryPoint&gt;</c>.
    /// </summary>
    public sealed class CoopMarketWebEntryPoint;
}
