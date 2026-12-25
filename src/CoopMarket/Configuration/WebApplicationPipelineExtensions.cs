using System.Security.Claims;
using CoopMarket.Accounts;
using CoopMarket.Data;
using Duende.IdentityServer.EntityFramework.DbContexts;

namespace CoopMarket.Configuration;

internal static class WebApplicationPipelineExtensions
{
    internal static async Task PrepareDatabaseAsync(this WebApplication app)
    {
        await using (AsyncServiceScope migrationScope = app.Services.CreateAsyncScope())
        {
            // Runs first and only in Development, so a fresh clone reaches a running host with a
            // single `dotnet run --project AppHost` rather than a manual migration-bundle step. The
            // readiness check right after this would otherwise fail closed on that same empty schema.
            await DevelopmentSeeder.ApplyDevelopmentMigrationsAsync(
                app.Environment,
                migrationScope.ServiceProvider.GetRequiredService<ApplicationDbContext>(),
                migrationScope.ServiceProvider.GetRequiredService<ConfigurationDbContext>(),
                migrationScope.ServiceProvider.GetRequiredService<PersistedGrantDbContext>());
        }

        await using (AsyncServiceScope scope = app.Services.CreateAsyncScope())
        {
            // Deployment applies reviewed migration bundles. The web process only verifies
            // readiness and must do so before any environment-specific seed operation. In
            // Development the migrations just above make this a no-op; it still runs there so
            // Development exercises the same gate Production relies on.
            await scope.ServiceProvider
                .GetRequiredService<IDatabaseSchemaReadinessValidator>()
                .EnsureReadyAsync();
        }

        await DevelopmentSeeder.SeedDevelopmentDataAsync(app.Environment, app.Services, app.Configuration);
    }

    internal static WebApplication UseCoopMarketPipeline(this WebApplication app)
    {
        if (!app.Environment.IsDevelopment())
        {
            app.UseExceptionHandler("/Error");
            app.UseStatusCodePagesWithReExecute("/Error");
            app.UseHsts();
        }

        app.UseDefaultSecurityHeaders();

        app.UseHttpsRedirection();
        app.UseCompressedStaticAssets();

        app.UseRouting();
        app.UseAuthentication();
        app.UseIdentityServer();
        app.UseAuthorization();

        // Anonymous on purpose: challenging here would hand the login page returnUrl=/ when the
        // console is where the user is actually going. The challenge happens at /Admin instead.
        // Someone signed in without the administrator role would only be refused there.
        app.MapGet("/", (ClaimsPrincipal user) => Results.Redirect(
                user.Identity?.IsAuthenticated == true && !user.IsInRole(Config.SysAdminRole) ? "/Account/Manage" : "/Admin"))
            .ExcludeFromDescription()
            .AllowAnonymous();

        app.MapRazorPages();
        app.MapAccountDeletion();
        app.MapAccountDetails();
        app.MapDefaultEndpoints();

        return app;
    }
}
