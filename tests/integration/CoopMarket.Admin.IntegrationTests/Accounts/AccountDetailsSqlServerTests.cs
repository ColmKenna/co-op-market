using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using CoopMarket.Accounts;
using CoopMarket.Admin.IntegrationTests.Infrastructure;
using CoopMarket.Configuration;
using CoopMarket.Data;
using CoopMarket.Services.Validation;
using Duende.IdentityServer.EntityFramework.DbContexts;
using Duende.IdentityServer.EntityFramework.Mappers;
using Duende.IdentityServer.Models;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace CoopMarket.Admin.IntegrationTests.Accounts;

/// <summary>Covers reading an account's details for another server, for the copy of their data that a member asks for.</summary>
[Collection(Task02SqlServerCollection.Name)]
public sealed class AccountDetailsSqlServerTests(Task02SqlServerFactory site) : IAsyncLifetime
{
    private const string Secret = "a secret for tests";
    private const string Password = "Password123!";
    private const string ReadScope = "accounts.read";
    private const string DeleteScope = "accounts.delete";

    private readonly string _run = Guid.NewGuid().ToString("N");

    public Task InitializeAsync() => RunAsync<ConfigurationDbContext>(async configuration =>
    {
        foreach (string scope in new[] { ReadScope, DeleteScope })
            if (!await configuration.ApiScopes.AnyAsync(existing => existing.Name == scope))
                configuration.ApiScopes.Add(new ApiScope(scope).ToEntity());
        configuration.Clients.AddRange(
            NewClient("reads", GrantTypes.ClientCredentials, ReadScope),
            NewClient("deletes", GrantTypes.ClientCredentials, DeleteScope),
            NewClient("person", GrantTypes.ResourceOwnerPassword, ReadScope));
        await configuration.SaveChangesAsync();
    });

    public Task DisposeAsync() => Task.CompletedTask;

    [Fact]
    public async Task Should_GiveOnePersonsDetailsAndConsents_ButNoSecrets()
    {
        ApplicationUser mary = await CreateMemberAsync("mary");
        await CreateMemberAsync("tom");

        using HttpResponseMessage response = await SendAsync(HttpMethod.Get, mary.Id, "reads");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.True(response.Headers.CacheControl?.NoStore);
        string text = await response.Content.ReadAsStringAsync();
        Assert.DoesNotContain("tom", text);
        JsonElement details = JsonSerializer.Deserialize<JsonElement>(text);
        // Before you add a field here, check that nobody could use it to sign in as this person.
        Assert.Equal(
            ["fullName", "email", "phoneNumber", "usesSecondFactor", "consents"],
            details.EnumerateObject().Select(field => field.Name));
        Assert.Equal(mary.FullName, details.GetProperty("fullName").GetString());
        Assert.Equal(mary.Email, details.GetProperty("email").GetString());
        Assert.False(details.GetProperty("usesSecondFactor").GetBoolean());
        JsonElement[] consents = [.. details.GetProperty("consents").EnumerateArray()];
        Assert.Equal(
            [("PrivacyNotice", PrivacyNotice.Version), ("AgeOver18", null)],
            consents.Select(consent => (consent.GetProperty("kind").GetString(), consent.GetProperty("noticeVersion").GetString())));
        Assert.All(consents, consent =>
            Assert.Equal(DateTimeOffset.UtcNow, consent.GetProperty("givenAtUtc").GetDateTimeOffset(), TimeSpan.FromMinutes(5)));
    }

    [Fact]
    public async Task Should_FetchAccountDetailsAndConsents_InASingleSqlQuery()
    {
        ApplicationUser mary = await CreateMemberAsync("single-query");
        int sqlQueries = 0;

        using var listener = new SqlQueryListener(sql =>
        {
            if (sql.Contains("AspNetUsers", StringComparison.OrdinalIgnoreCase) ||
                sql.Contains("ConsentRecords", StringComparison.OrdinalIgnoreCase))
                Interlocked.Increment(ref sqlQueries);
        });

        using HttpResponseMessage response = await SendAsync(HttpMethod.Get, mary.Id, "reads");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(1, Volatile.Read(ref sqlQueries));
    }

    private sealed class SqlQueryListener : IDisposable, IObserver<System.Diagnostics.DiagnosticListener>,
        IObserver<KeyValuePair<string, object?>>
    {
        private readonly Action<string> _onSql;
        private readonly IDisposable _allSubscription;
        private readonly List<IDisposable> _subscriptions = [];

        public SqlQueryListener(Action<string> onSql)
        {
            _onSql = onSql;
            _allSubscription = System.Diagnostics.DiagnosticListener.AllListeners.Subscribe(this);
        }

        public void OnNext(System.Diagnostics.DiagnosticListener value)
        {
            if (value.Name == DbLoggerCategory.Name)
                lock (_subscriptions)
                    _subscriptions.Add(value.Subscribe(this));
        }

        public void OnNext(KeyValuePair<string, object?> value)
        {
            if (value.Key == Microsoft.EntityFrameworkCore.Diagnostics.RelationalEventId.CommandExecuting.Name &&
                value.Value is Microsoft.EntityFrameworkCore.Diagnostics.CommandEventData data)
                _onSql(data.Command.CommandText);
        }

        public void OnError(Exception error) { }
        public void OnCompleted() { }

        public void Dispose()
        {
            _allSubscription.Dispose();
            lock (_subscriptions)
                foreach (IDisposable sub in _subscriptions)
                    sub.Dispose();
        }
    }

    [Fact]
    public async Task Should_FindNothing_When_TheAccountIsGone()
    {
        using HttpResponseMessage response = await SendAsync(HttpMethod.Get, Guid.NewGuid().ToString(), "reads");

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    [Theory]
    [InlineData("GET", null, HttpStatusCode.Unauthorized)]
    [InlineData("GET", "deletes", HttpStatusCode.Unauthorized)] // may do something else
    [InlineData("GET", "person", HttpStatusCode.Forbidden)] // belongs to a member, even the account's owner
    [InlineData("DELETE", "reads", HttpStatusCode.Unauthorized)] // may only read
    public async Task Should_RefuseEveryoneButTheServerWithTheRightPermission(string method, string? client, HttpStatusCode expected)
    {
        ApplicationUser mary = await CreateMemberAsync("mary");

        using HttpResponseMessage response = await SendAsync(new HttpMethod(method), mary.Id, client);

        Assert.Equal(expected, response.StatusCode);
        Assert.DoesNotContain(mary.FullName!, await response.Content.ReadAsStringAsync());
        await RunAsync<ApplicationDbContext>(async db => Assert.True(await db.Users.AnyAsync(user => user.Id == mary.Id)));
    }

    /// <summary>A developer's database may date from before the API could read account details.</summary>
    [Fact]
    public async Task Should_AllowAnExistingServerToRead_When_SeedingAgain()
    {
        using var factory = new AdminWebFactory();
        var service = new SeedServiceSpec("the-api", Secret);
        await factory.RunInScopeAsync(async services =>
        {
            var configuration = services.GetRequiredService<ConfigurationDbContext>();
            Client old = service.ToClient();
            old.AllowedScopes = [DeleteScope];
            configuration.Clients.Add(old.ToEntity());
            await configuration.SaveChangesAsync();
        });

        for (int run = 0; run < 2; run++)
            await factory.RunInScopeAsync(services => SeedData.SeedClientsAndResourcesAsync(
                services.GetRequiredService<ConfigurationDbContext>(),
                [new SeedClientSpec("website", "Website", AbsoluteHttpUri.Create("https://localhost:5001"), Secret)],
                TokenLifetimes.Default, [service]));

        await factory.RunInScopeAsync(async services =>
        {
            var client = await services.GetRequiredService<ConfigurationDbContext>().Clients.AsNoTracking()
                .Include(client => client.AllowedScopes).SingleAsync(client => client.ClientId == "the-api");
            Assert.Equal([DeleteScope, ReadScope], client.AllowedScopes.Select(allowed => allowed.Scope).Order());
        });
    }

    private string ClientId(string name) => $"{name}-{_run}";

    private Duende.IdentityServer.EntityFramework.Entities.Client NewClient(
        string name, ICollection<string> grantTypes, string scope) =>
        new Client
        {
            ClientId = ClientId(name),
            AllowedGrantTypes = grantTypes,
            ClientSecrets = { new Secret(Secret.Sha256()) },
            AllowedScopes = { scope }
        }.ToEntity();

    private async Task RunAsync<TService>(Func<TService, Task> action) where TService : notnull
    {
        await using AsyncServiceScope scope = site.Services.CreateAsyncScope();
        await action(scope.ServiceProvider.GetRequiredService<TService>());
    }

    private string EmailOf(string name) => $"{name}-{_run}@example.com";

    private async Task<ApplicationUser> CreateMemberAsync(string name)
    {
        var user = new ApplicationUser
        {
            UserName = EmailOf(name), Email = EmailOf(name), EmailConfirmed = true, FullName = $"{name} {_run}"
        };
        await RunAsync<AccountRegistration>(async registration =>
            Assert.True((await registration.CreateAsync(user, name, Password, CancellationToken.None)).Succeeded));
        return user;
    }

    private async Task<HttpResponseMessage> SendAsync(HttpMethod method, string accountId, string? client)
    {
        using HttpClient http = site.CreateClient(new WebApplicationFactoryClientOptions
        {
            BaseAddress = new Uri("https://localhost"),
            AllowAutoRedirect = false
        });
        using var request = new HttpRequestMessage(method, $"/api/accounts/{accountId}");
        if (client is not null)
        {
            var form = new Dictionary<string, string>
            {
                ["client_id"] = ClientId(client), ["client_secret"] = Secret,
                ["grant_type"] = client == "person" ? "password" : "client_credentials"
            };
            if (client == "person")
                (form["username"], form["password"]) = (EmailOf("mary"), Password);
            using HttpResponseMessage response = await http.PostAsync("/connect/token", new FormUrlEncodedContent(form));
            response.EnsureSuccessStatusCode();
            string token = (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("access_token").GetString()!;
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        }

        return await http.SendAsync(request);
    }
}
