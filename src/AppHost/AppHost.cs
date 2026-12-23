// Run these from the AppHost directory. Identity-only mode needs just SQL and the administrator.
//
//   dotnet user-secrets set "Parameters:sql-password"            "<a strong SQL Server SA password>"
//   dotnet user-secrets set "Parameters:seed-sysadmin-password"  "<a strong password>"
// samples:begin
//
// Additional parameters for Samples:Enabled=true (the default):
//   dotnet user-secrets set "Parameters:razor-client-secret"     "<a random secret string>"
//   dotnet user-secrets set "Parameters:spa-bff-client-secret"   "<a random secret string>"
//   dotnet user-secrets set "Parameters:seed-test-user-password" "<a strong password>"
// samples:end

using Microsoft.Extensions.Configuration;

IDistributedApplicationBuilder builder = DistributedApplication.CreateBuilder(args);

int? sqlPort = builder.Configuration.GetValue<int?>("SqlServer:Port");

if (string.IsNullOrEmpty(builder.Configuration["Parameters:sql-password"]))
    throw new InvalidOperationException(
        "Missing required secret 'Parameters:sql-password'. Set it with: " +
        "dotnet user-secrets set \"Parameters:sql-password\" \"<password>\" (run from AppHost).");

IResourceBuilder<ParameterResource> sqlPassword = builder.AddParameter("sql-password", true);
IResourceBuilder<ParameterResource> sysAdminPassword = builder.AddParameter("seed-sysadmin-password", true);

IResourceBuilder<SqlServerServerResource> sqlServer = builder.AddSqlServer("sqlserver", sqlPassword, sqlPort)
    // Pin the image so the AppHost runs the same SQL Server as the
    // Testcontainers suite (Task02SqlServerFactory). An existing 2022 data volume is upgraded in place
    // on first start and cannot be opened by 2022 again.
    .WithImageTag("2025-latest")
    .WithDataVolume("coopmarket-sqlserver-data");

IResourceBuilder<SqlServerDatabaseResource> identityDb = sqlServer.AddDatabase("IdentityDb");
IResourceBuilder<SqlServerDatabaseResource> identityConfigDb = sqlServer.AddDatabase("IdentityConfigDb");
IResourceBuilder<SqlServerDatabaseResource> identityOperationalDb = sqlServer.AddDatabase("IdentityOperationalDb");

// Catches every account email. Read them at http://localhost:8025.
var mailpit = builder.AddContainer("mailpit", "axllent/mailpit", "v1.35.1")
    .WithHttpEndpoint(8025, targetPort: 8025, name: "http")
    .WithEndpoint(targetPort: 1025, name: "smtp");
EndpointReference smtp = mailpit.GetEndpoint("smtp");

var identityServer = builder.AddDotnetProject("identityserver", "../CoopMarket/CoopMarket.csproj")
    .WithReference(identityDb)
    .WithReference(identityConfigDb)
    .WithReference(identityOperationalDb)
    .WaitFor(sqlServer)
    .WithHttpsEndpoint(7201, name: "https")
    .WithEnvironment("Seed__SysAdminPassword", sysAdminPassword)
    .WithEnvironment("Email__Host", $"{smtp.Property(EndpointProperty.Host)}")
    .WithEnvironment("Email__Port", $"{smtp.Property(EndpointProperty.Port)}")
    .WithEnvironment("Email__Security", "None")
    .WithEnvironment("Email__FromAddress", "accounts@example.com")
    .WithEnvironment("Accounts__AllowRegistration", "true");

// samples:begin
if (builder.Configuration.GetValue("Samples:Enabled", true))
    AddCoopMarketSample();

// samples:end

builder.Build().Run();

// samples:begin
void AddCoopMarketSample()
{
    var razorClientSecret = builder.AddParameter("razor-client-secret", true);
    var spaBffClientSecret = builder.AddParameter("spa-bff-client-secret", true);
    var testUserPassword = builder.AddParameter("seed-test-user-password", true);

    identityServer
        .WithEnvironment("Seed__Clients__coopmarket-web__DisplayName", "CoopMarket Razor Web App")
        .WithEnvironment("Seed__Clients__coopmarket-web__Uri", "https://localhost:7203")
        .WithEnvironment("Seed__Clients__coopmarket-web__Secret", razorClientSecret)
        .WithEnvironment("Seed__Clients__coopmarket-spa-bff__DisplayName", "CoopMarket SPA (BFF)")
        .WithEnvironment("Seed__Clients__coopmarket-spa-bff__Uri", "https://localhost:7204")
        .WithEnvironment("Seed__Clients__coopmarket-spa-bff__Secret", spaBffClientSecret)
        .WithEnvironment("Seed__TestUserPassword", testUserPassword);

    var orderingDb = sqlServer.AddDatabase("OrderingDb");
    var coopMarketApi = builder.AddDotnetProject("coopmarket-api", "../CoopMarket.Api/CoopMarket.Api.csproj")
        .WithHttpsEndpoint(7202, name: "https")
        .WithReference(orderingDb)
        .WaitFor(sqlServer)
        .WithReference(identityServer)
        .WaitFor(identityServer)
        .WithEnvironment("Auth__Authority", "https://localhost:7201");

    builder.AddDotnetProject("coopmarket-web", "../CoopMarket.Web/CoopMarket.Web.csproj")
        .WithHttpsEndpoint(7203, name: "https")
        .WithReference(coopMarketApi)
        .WithReference(identityServer)
        .WaitFor(identityServer)
        .WaitFor(coopMarketApi)
        .WithEnvironment("Auth__Authority", "https://localhost:7201")
        .WithEnvironment("Auth__ClientId", "coopmarket-web")
        .WithEnvironment("Auth__ClientSecret", razorClientSecret);

    var spaClient = builder.AddViteApp("coopmarket-spa-client", "../CoopMarket.Spa.Client");

    builder.AddDotnetProject("coopmarket-spa-bff", "../CoopMarket.Spa.Bff/CoopMarket.Spa.Bff.csproj")
        .WithHttpsEndpoint(7204, name: "https")
        .WithReference(coopMarketApi)
        .WithReference(spaClient)
        .WithReference(identityServer)
        .WaitFor(identityServer)
        .WaitFor(coopMarketApi)
        .WaitFor(spaClient)
        .WithEnvironment("Auth__Authority", "https://localhost:7201")
        .WithEnvironment("Auth__ClientId", "coopmarket-spa-bff")
        .WithEnvironment("Auth__ClientSecret", spaBffClientSecret);
}
// samples:end
