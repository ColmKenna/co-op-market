using CoopMarket.Accounts;
using CoopMarket.Configuration;
using CoopMarket.Data;

WebApplicationBuilder builder = WebApplication.CreateBuilder(args);

builder.AddServiceDefaults();
builder.AddStaticAssetCompression();
builder.AddPlatformConfiguration();
builder.Services.AddCoopMarketIdentity(builder.Configuration);
builder.AddCoopMarketIdentityServer();
builder.Services.AddAccountDeletion();
builder.Services.AddAccountDetails();
builder.Services.AddAdminPagesAndServices();

WebApplication app = builder.Build();

if (args.Contains("--bootstrap-admin"))
{
    await AdminBootstrapper.BootstrapSysAdminAsync(app.Services, app.Configuration);
    return;
}

await app.PrepareDatabaseAsync();
app.UseCoopMarketPipeline();

app.Run();

public sealed partial class Program;
