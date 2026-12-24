using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Json;
using CoopMarket.Api;
using CoopMarket.Modules;
using CoopMarket.Modules.Refusals;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace CoopMarket.Platform.IntegrationTests;

[Collection(SqlServerCollection.Name)]
public sealed class ApiRefusalTests : IAsyncLifetime
{
    private readonly string _connectionString;
    private readonly ErrorLog _errors = new();
    private readonly WebApplicationFactory<CoopMarketApiEntryPoint> _factory;

    public ApiRefusalTests(SqlServerFixture sqlServer)
    {
        _connectionString = sqlServer.ConnectionStringFor($"CoopMarket_{Guid.NewGuid():N}");
        _factory = new WebApplicationFactory<CoopMarketApiEntryPoint>().WithWebHostBuilder(builder =>
        {
            builder.UseEnvironment("Development");
            builder.UseSetting("Verification:EvidenceKey", ApiFactory.EvidenceKey);
            builder.UseSetting("AccountDeletion:ClientSecret", "only for tests");
            builder.UseSetting($"ConnectionStrings:{ModuleDatabaseExtensions.ConnectionName}", _connectionString);
            builder.UseTestAuthentication();
            builder.ConfigureLogging(logging => logging.AddProvider(_errors));
        });
    }

    public Task InitializeAsync() => Task.CompletedTask;

    public async Task DisposeAsync()
    {
        await _factory.DisposeAsync();
        await using RefusalsDbContext db = RefusalRecords.OpenDatabase(_connectionString);
        await db.Database.EnsureDeletedAsync();
    }

    [Fact]
    public async Task Should_RecordWhoAskedForWhat_When_PermissionIsMissing()
    {
        using HttpClient alice = ClientFor("alice|profile||Ally");
        using HttpResponseMessage response = await alice.GetAsync("/api/v1/me?email=alice@example.com");

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        RefusedRequest refused = Assert.Single(await RefusalRecords.ReadAsync(_connectionString));
        Assert.Equal("alice", refused.AccountId);
        Assert.Equal("CoopMarket.Api", refused.Site);
        Assert.Equal("GET", refused.Method);
        Assert.Equal("/api/v1/me", refused.Address);
        Assert.NotEmpty(refused.TraceId);
        Assert.Equal(DateTimeOffset.UtcNow, refused.RefusedAtUtc, TimeSpan.FromMinutes(1));
    }

    /// <summary>A new column has to be weighed against the privacy rule before it joins a permanent record.</summary>
    [Fact]
    public void Should_HoldNoPersonalDetails()
    {
        using RefusalsDbContext db = RefusalRecords.OpenDatabase(_connectionString);

        Assert.Equal(
            ["AccountId", "Address", "Id", "Method", "RefusedAtUtc", "Site", "TraceId"],
            db.Model.FindEntityType(typeof(RefusedRequest))!.GetProperties().Select(property => property.Name).Order());
        Assert.False(db.Database.HasPendingModelChanges());
    }

    [Fact]
    public async Task Should_RecordTheApplication_When_AnEndpointRefusesPartway()
    {
        using HttpClient application = ClientFor("|api"); // passes the rules, but has no account
        using HttpResponseMessage response =
            await application.PutAsJsonAsync("/api/v1/members/me", new { displayName = "Ally" });

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        RefusedRequest refused = Assert.Single(await RefusalRecords.ReadAsync(_connectionString));
        Assert.Equal("test-client", refused.AccountId);
        Assert.Equal("PUT", refused.Method);
    }

    [Fact]
    public async Task Should_RecordNothing_When_SignedOutOrAllowed()
    {
        using HttpClient visitor = _factory.CreateClient();
        using HttpClient alice = ClientFor("alice|api");

        using HttpResponseMessage refused = await visitor.GetAsync("/api/v1/me");
        using HttpResponseMessage allowed = await alice.GetAsync("/api/v1/me");

        Assert.Equal(HttpStatusCode.Unauthorized, refused.StatusCode);
        Assert.Equal(HttpStatusCode.OK, allowed.StatusCode);
        Assert.Empty(await RefusalRecords.ReadAsync(_connectionString));
    }

    [Fact]
    public async Task Should_KeepTheRecordShortEnough_When_TheRequestIsNot()
    {
        await using AsyncServiceScope scope = _factory.Services.CreateAsyncScope();
        var context = new Microsoft.AspNetCore.Http.DefaultHttpContext
        {
            User = new(new System.Security.Claims.ClaimsIdentity([new("sub", "alice")], "test")),
            Request = { Method = new string('A', 50), Path = "/" + new string('é', 3000) }
        };
        await scope.ServiceProvider.GetRequiredService<RefusalLog>().RecordAsync(context);

        RefusedRequest record = Assert.Single(await RefusalRecords.ReadAsync(_connectionString));
        Assert.Equal(RefusalsDbContext.MethodMaxLength, record.Method.Length);
        Assert.Equal(RefusalsDbContext.AddressMaxLength, record.Address.Length);
    }

    [Theory]
    [InlineData("UPDATE [security].[RefusedRequests] SET [AccountId] = 'bob'")]
    [InlineData("DELETE FROM [security].[RefusedRequests]")]
    public async Task Should_KeepTheRecord_When_SomethingTriesToChangeIt(string command)
    {
        using HttpClient alice = ClientFor("alice|profile");
        using HttpResponseMessage response = await alice.GetAsync("/api/v1/me");
        await using RefusalsDbContext db = RefusalRecords.OpenDatabase(_connectionString);

        SqlException error = await Assert.ThrowsAsync<SqlException>(() => db.Database.ExecuteSqlRawAsync(command));

        Assert.Contains("permanent record", error.Message);
        Assert.Equal("alice", Assert.Single(await RefusalRecords.ReadAsync(_connectionString)).AccountId);
    }

    [Fact]
    public async Task Should_StillRefuseAndLogAnError_When_TheRecordCannotBeSaved()
    {
        using HttpClient alice = ClientFor("alice|profile");
        await using (RefusalsDbContext db = RefusalRecords.OpenDatabase(_connectionString))
            await db.Database.ExecuteSqlRawAsync("DROP TABLE [security].[RefusedRequests]");

        using HttpResponseMessage response = await alice.GetAsync("/api/v1/me");

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        Assert.Contains(_errors.Messages, message => message.Contains("GET /api/v1/me by alice"));
    }

    private HttpClient ClientFor(string user)
    {
        HttpClient client = _factory.CreateClient();
        client.DefaultRequestHeaders.Authorization = new(TestAuthHandler.SchemeName, user);
        return client;
    }

    private sealed class ErrorLog : ILoggerProvider, ILogger
    {
        public ConcurrentQueue<string> Messages { get; } = [];

        public ILogger CreateLogger(string categoryName) => this;

        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => logLevel >= LogLevel.Error;

        public void Log<TState>(
            LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
        {
            if (IsEnabled(logLevel))
                Messages.Enqueue(formatter(state, exception));
        }

        public void Dispose()
        {
        }
    }
}
