// Run these from the AppHost directory.
//
//   dotnet user-secrets set "Parameters:sql-password"            "<a strong SQL Server SA password>"
//   dotnet user-secrets set "Parameters:seed-sysadmin-password"  "<a strong password>"
//   dotnet user-secrets set "Parameters:razor-client-secret"     "<a random secret string>"
//   dotnet user-secrets set "Parameters:seed-test-user-password" "<a strong password>"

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

var razorClientSecret = builder.AddParameter("razor-client-secret", true);
var testUserPassword = builder.AddParameter("seed-test-user-password", true);

identityServer
    .WithEnvironment("Seed__Clients__coopmarket-web__DisplayName", "coop-market")
    .WithEnvironment("Seed__Clients__coopmarket-web__Uri", "https://localhost:7203")
    .WithEnvironment("Seed__Clients__coopmarket-web__Secret", razorClientSecret)
    .WithEnvironment("IdentityServer__BackChannelLogout__AllowedHosts__0", "localhost")
    .WithEnvironment("Seed__TestUserPassword", testUserPassword);

// Lets the API ask for an account to be deleted. Kept outside the repository, because the database keeps its hash.
var accountDeletionSecret = builder.AddParameter(
    "account-deletion-secret", new GenerateParameterDefault { MinLength = 48, Special = false }, secret: true, persist: true);
identityServer.WithEnvironment("Seed__AccountDeletionClients__coopmarket-api__Secret", accountDeletionSecret);

var coopMarketDb = sqlServer.AddDatabase("CoopMarketDb");
// Made on the first run and kept outside the repository, because it has to open what was encrypted before.
var evidenceKey = builder.AddParameter(
    "evidence-key", new GenerateParameterDefault { MinLength = 48, Special = false }, secret: true, persist: true);
var coopMarketApi = builder.AddDotnetProject("coopmarket-api", "../CoopMarket.Api/CoopMarket.Api.csproj")
    .WithHttpsEndpoint(7202, name: "https")
    .WithReference(coopMarketDb)
    .WaitFor(sqlServer)
    .WithReference(identityServer)
    .WaitFor(identityServer)
    .WithEnvironment("Auth__Authority", "https://localhost:7201")
    .WithEnvironment("Verification__EvidenceKey", evidenceKey)
    .WithEnvironment("AccountDeletion__ClientSecret", accountDeletionSecret)
    .WithEnvironment("Email__Host", $"{smtp.Property(EndpointProperty.Host)}")
    .WithEnvironment("Email__Port", $"{smtp.Property(EndpointProperty.Port)}")
    .WithEnvironment("Email__Security", "None")
    .WithEnvironment("Email__FromAddress", "notifications@example.com")
    .WithEnvironment("Email__WebsiteUrl", "https://localhost:7203");

// Optional. Without it, members can't include money in what they agree.
if (!string.IsNullOrEmpty(builder.Configuration["Parameters:stripe-test-secret-key"]))
    coopMarketApi.WithEnvironment("SharingPayments__StripeSecretKey", builder.AddParameter("stripe-test-secret-key", true));

builder.AddDotnetProject("coopmarket-web", "../CoopMarket.Web/CoopMarket.Web.csproj")
    .WithHttpsEndpoint(7203, name: "https")
    .WithReference(coopMarketApi)
    .WithReference(coopMarketDb)
    .WithReference(identityServer)
    .WaitFor(identityServer)
    .WaitFor(coopMarketApi)
    .WithEnvironment("Auth__Authority", "https://localhost:7201")
    .WithEnvironment("Accounts__AllowRegistration", "true")
    .WithEnvironment("Auth__ClientId", "coopmarket-web")
    .WithEnvironment("Auth__ClientSecret", razorClientSecret);

builder.Build().Run();
