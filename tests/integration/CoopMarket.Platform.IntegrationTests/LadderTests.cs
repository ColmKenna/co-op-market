using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using CoopMarket.Api;
using CoopMarket.Api.Email;
using CoopMarket.Api.Modules.Exchanges.Data;
using CoopMarket.Api.Modules.Members;
using CoopMarket.Modules;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Time.Testing;
using SkiaSharp;

namespace CoopMarket.Platform.IntegrationTests;

/// <summary>Alice lends a ladder, or shares it as if it were produce. Bob and Carol would like it.</summary>
public abstract class LadderTests : IAsyncLifetime
{
    protected FakeTimeProvider Clock { get; } = new(new DateTimeOffset(2026, 7, 1, 12, 0, 0, TimeSpan.Zero))
    {
        AutoAdvanceAmount = TimeSpan.FromMilliseconds(1) // so that later alerts are newer
    };

    private protected FakeAccounts SignInServer { get; } = new();
    private protected FakeEmailSender EmailSender { get; } = new();
    private readonly string _connectionString;
    private readonly WebApplicationFactory<CoopMarketApiEntryPoint> _factory;
    protected virtual bool IsProduce => false;
    protected Guid ListingId { get; } = Guid.NewGuid();
    protected Guid RequestId { get; } = Guid.NewGuid();
    protected HttpClient Alice { get; private set; } = null!;
    protected HttpClient Bob { get; private set; } = null!;
    protected HttpClient Carol { get; private set; } = null!;

    protected LadderTests(SqlServerFixture sqlServer, Action<IServiceCollection>? configureServices = null)
    {
        _connectionString = sqlServer.ConnectionStringFor($"CoopMarket_{Guid.NewGuid():N}");
        _factory = new WebApplicationFactory<CoopMarketApiEntryPoint>().WithWebHostBuilder(builder =>
        {
            builder.UseEnvironment("Development");
            builder.UseSetting("Verification:EvidenceKey", ApiFactory.EvidenceKey);
            builder.UseSetting("AccountDeletion:ClientSecret", "only for tests");
            builder.UseSetting(
                $"ConnectionStrings:{ModuleDatabaseExtensions.ConnectionName}",
                _connectionString);
            builder.UseTestAuthentication();
            builder.ConfigureTestServices(services =>
            {
                services.AddSingleton<TimeProvider>(Clock);
                services.AddSingleton<ISignInAccounts>(SignInServer);
                services.AddSingleton<IAccountDetails>(SignInServer);
                services.AddSingleton<IApiEmailSender>(EmailSender);
                ConfigureTestServices(services);
                configureServices?.Invoke(services);
            });
        });
    }

    protected virtual void ConfigureTestServices(IServiceCollection services)
    {
    }

    public virtual async Task InitializeAsync()
    {
        Alice = await SignInAsync("alice", "Ally");
        Bob = await SignInAsync("bob", "Bobby");
        Carol = await SignInAsync("carol", "Caz");
        using HttpResponseMessage response = await SaveListingAsync("");
        response.EnsureSuccessStatusCode();
    }

    public async Task DisposeAsync()
    {
        await _factory.DisposeAsync();
        await using var db = new ExchangesDbContext(
            new DbContextOptionsBuilder<ExchangesDbContext>().UseSqlServer(_connectionString).Options);
        // The API may still be busy with what it does after a response, such as looking for restocks. One of its connections can
        // then get in the way of dropping the database, so try again until the API is done. EF wraps some of these errors.
        for (int attempt = 1; ; attempt++)
        {
            try
            {
                await db.Database.EnsureDeletedAsync();
                return;
            }
            catch (Exception exception) when (attempt < 40 && exception.GetBaseException() is SqlException)
            {
                await Task.Delay(250);
            }
        }
    }

    protected static (string?, Guid, string?, string?) Read(JsonElement alert) => (
        alert.GetProperty("kind").GetString(), alert.GetProperty("subjectId").GetGuid(),
        alert.GetProperty("title").GetString(), alert.GetProperty("actorName").GetString());

    protected async Task<HttpStatusCode> AskAsync(HttpClient client, Guid? id = null, int? daysOpen = null)
    {
        using HttpResponseMessage response = await client.PutAsJsonAsync(
            $"/api/v1/requests/{id ?? RequestId}", new { listingId = ListingId, purpose = " Painting ", timing = "Saturday", daysOpen });
        return response.StatusCode;
    }

    protected async Task<HttpStatusCode> AnswerAsync(HttpClient client, bool accept, Guid? id = null)
    {
        using HttpResponseMessage response =
            await client.PutAsJsonAsync($"/api/v1/requests/{id ?? RequestId}/answer", new { accept });
        return response.StatusCode;
    }

    protected async Task<HttpStatusCode> ExtendAsync(HttpClient client)
    {
        using HttpResponseMessage response = await client.PostAsync($"/api/v1/requests/{RequestId}/extension", null);
        return response.StatusCode;
    }

    protected Task<JsonElement> RequestAsync(HttpClient client) =>
        client.GetFromJsonAsync<JsonElement>($"/api/v1/requests/{RequestId}");

    protected async Task<string?> StatusAsync() => (await RequestAsync(Bob)).GetProperty("status").GetString();

    protected static async Task<JsonElement[]> RequestsAsync(HttpClient client) =>
        [.. (await client.GetFromJsonAsync<JsonElement>("/api/v1/requests")).EnumerateArray()];

    protected static async Task<JsonElement[]> AlertsAsync(HttpClient client, string list = "alerts") =>
        [.. (await client.GetFromJsonAsync<JsonElement>("/api/v1/alerts")).GetProperty(list).EnumerateArray()];

    protected static async Task<int> CountUnseenAsync(HttpClient client) =>
        (await client.GetFromJsonAsync<JsonElement>("/api/v1/alerts/unseen")).GetProperty("count").GetInt32();

    protected static async Task MarkSeenAsync(HttpClient client, params JsonElement[] alerts)
    {
        using HttpResponseMessage response = await client.PostAsJsonAsync(
            "/api/v1/alerts/seen", new { ids = alerts.Select(alert => alert.GetProperty("id").GetGuid()) });
        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
    }

    protected static async Task SetAreaAsync(HttpClient client, string place)
    {
        using HttpResponseMessage response = await client.PutAsJsonAsync("/api/v1/members/me/area", new { place });
        response.EnsureSuccessStatusCode();
    }

    protected async Task<JsonElement[]> WaitForAlertsAsync(HttpClient client, string list)
    {
        await WaitForAsync(async () => (await AlertsAsync(client, list)).Length > 0);
        return await AlertsAsync(client, list);
    }

    /// <summary>
    ///     Lets the jobs that run every minute do their work. A test that runs a job itself must not move the clock with this or
    ///     with <c>Clock.Advance</c>, because both would run at once. <c>Clock.AdjustTime</c> changes the time without starting jobs.
    /// </summary>
    protected async Task WaitForAsync(Func<Task<bool>> condition)
    {
        for (int attempt = 0; attempt < 120; attempt++)
        {
            if (await condition())
                return;
            Clock.Advance(TimeSpan.FromMinutes(1));
            await Task.Delay(250);
        }

        Assert.Fail("The job didn't do its work.");
    }

    /// <summary>Waits for something without moving the clock, so no job starts.</summary>
    protected static async Task WaitUntilAsync(Func<Task<bool>> condition)
    {
        for (int attempt = 0; attempt < 300; attempt++)
        {
            if (await condition())
                return;
            await Task.Delay(100);
        }

        Assert.Fail("It didn't happen.");
    }

    protected async Task<HttpResponseMessage> SaveListingAsync(string address, string title = "Ladder", bool keepPhoto = false, Guid? id = null)
    {
        using var form = new MultipartFormDataContent
        {
            { new StringContent(title), "title" },
            { new StringContent("Six metres"), "description" },
            { new StringContent("Cork"), "place" }
        };
        if (IsProduce)
        {
            form.Add(new StringContent("Produce"), "kind");
            form.Add(new StringContent("2 kg"), "quantity");
            form.Add(new StringContent("2026-07-20"), "useBy");
        }

        if (keepPhoto)
        {
            JsonElement listing = await Alice.GetFromJsonAsync<JsonElement>($"/api/v1/listings/{ListingId}");
            form.Add(new StringContent(listing.GetProperty("photoIds")[0].GetGuid().ToString()), "keepPhotos");
        }
        else
        {
            using var bitmap = new SKBitmap(20, 10);
            using SKData photo = bitmap.Encode(SKEncodedImageFormat.Png, 100);
            form.Add(new ByteArrayContent(photo.ToArray()), "photos", "photo.png");
        }

        return await Alice.PutAsync($"/api/v1/listings/{id ?? ListingId}{address}", form);
    }

    /// <summary>Signs in without a member profile.</summary>
    protected HttpClient SignInAs(string account, string roles)
    {
        HttpClient client = _factory.CreateClient();
        client.DefaultRequestHeaders.Authorization = new(TestAuthHandler.SchemeName, $"{account}|api|{roles}");
        return client;
    }

    protected HttpClient OpenVisitor() => _factory.CreateClient();

    protected async Task<HttpClient> SignInAsync(string account, string displayName)
    {
        HttpClient client = _factory.CreateClient();
        client.DefaultRequestHeaders.Authorization = new(TestAuthHandler.SchemeName, account + "|api");
        using HttpResponseMessage response = await client.PutAsJsonAsync("/api/v1/members/me", new { displayName });
        response.EnsureSuccessStatusCode();
        return client;
    }

    protected IServiceProvider Services => _factory.Services;

    protected async Task<TResult> WithAsync<TService, TResult>(Func<TService, Task<TResult>> action) where TService : notnull
    {
        await using AsyncServiceScope scope = _factory.Services.CreateAsyncScope();
        return await action(scope.ServiceProvider.GetRequiredService<TService>());
    }

    /// <summary>Bob proposes and Alice accepts.</summary>
    /// <returns>The agreed terms.</returns>
    protected async Task<Guid> AgreeOnAsync(string inReturn, string returnBy = "2026-07-10")
    {
        var proposal = Guid.NewGuid();
        await ProposeAsync(Bob, inReturn, proposal, returnBy: returnBy);
        Assert.Equal(HttpStatusCode.NoContent, await AgreeAsync(Alice, proposal));
        return proposal;
    }

    protected Task<HttpStatusCode> ConfirmAsync(HttpClient client, Guid terms, Guid? exchange = null) =>
        StatusOfAsync(client.PutAsJsonAsync($"/api/v1/exchanges/{exchange ?? RequestId}/handover", new { termsId = terms }));

    protected Task<HttpStatusCode> TakeBackAsync(HttpClient client) =>
        StatusOfAsync(client.DeleteAsync($"/api/v1/exchanges/{RequestId}/handover"));

    protected Task<HttpStatusCode> ReturnAsync(HttpClient client) =>
        StatusOfAsync(client.PostAsync($"/api/v1/exchanges/{RequestId}/return", null));

    /// <summary>Agrees terms, and then both members confirm that it changed hands.</summary>
    protected async Task HandOverAsync(string returnBy = "2026-07-10")
    {
        Guid terms = await AgreeOnAsync("Eggs", returnBy);
        Assert.Equal(HttpStatusCode.NoContent, await ConfirmAsync(Alice, terms));
        Assert.Equal(HttpStatusCode.NoContent, await ConfirmAsync(Bob, terms));
    }

    protected Task<HttpStatusCode> WriteAsync(HttpClient client, string text, Guid? id = null) =>
        StatusOfAsync(client.PutAsJsonAsync($"/api/v1/exchanges/{RequestId}/messages/{id ?? Guid.NewGuid()}", new { text }));

    protected Task<HttpStatusCode> ProposeAsync(
        HttpClient client, string inReturn = "Nothing", Guid? id = null, Guid? exchange = null, string returnBy = "2026-07-10") =>
        StatusOfAsync(client.PutAsJsonAsync(
            $"/api/v1/exchanges/{exchange ?? RequestId}/proposals/{id ?? Guid.NewGuid()}", new { inReturn, returnBy }));

    protected Task<HttpStatusCode> AgreeAsync(HttpClient client, Guid proposal, Guid? exchange = null) =>
        StatusOfAsync(client.PostAsync($"/api/v1/exchanges/{exchange ?? RequestId}/proposals/{proposal}/acceptance", null));

    protected Task<HttpStatusCode> CloseAsync(HttpClient client, string? reason, Guid? exchange = null) =>
        StatusOfAsync(client.PostAsJsonAsync($"/api/v1/exchanges/{exchange ?? RequestId}/closing", new { reason }));

    /// <returns>The fields that were wrong.</returns>
    protected static async Task<string[]> ErrorsAsync(Task<HttpResponseMessage> call)
    {
        using HttpResponseMessage response = await call;
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        JsonElement errors = (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("errors");
        return [.. errors.EnumerateObject().Select(error => error.Name).Order()];
    }

    protected static async Task<HttpStatusCode> StatusOfAsync(Task<HttpResponseMessage> call)
    {
        using HttpResponseMessage response = await call;
        return response.StatusCode;
    }

    protected Task<JsonElement> ExchangeAsync(HttpClient client) =>
        client.GetFromJsonAsync<JsonElement>($"/api/v1/exchanges/{RequestId}");

    protected async Task<string?> ExchangeStatusAsync() => (await ExchangeAsync(Bob)).GetProperty("status").GetString();

    protected static JsonElement[] Messages(JsonElement exchange) => [.. exchange.GetProperty("messages").EnumerateArray()];

    protected async Task<bool> IsOfferedAsync() =>
        (await Carol.GetFromJsonAsync<JsonElement>($"/api/v1/listings/{ListingId}")).GetProperty("isAvailable").GetBoolean();
}

/// <summary>Stands in for the sign-in server, and remembers which accounts it was asked to delete.</summary>
internal sealed class FakeAccounts : ISignInAccounts, IAccountDetails
{
    /// <summary>What reading an account waits for.</summary>
    public Task Delay { get; set; } = Task.CompletedTask;

    /// <summary>What happens elsewhere while an account is read.</summary>
    public Func<Task>? WhileLookingUp { get; set; }

    public async Task<AccountDetails> GetAsync(string accountId, CancellationToken cancellationToken)
    {
        await Delay;
        if (WhileLookingUp is { } happens)
            await happens();
        return IsUnreachable
            ? throw new HttpRequestException("The sign-in server can't be reached.")
            : new AccountDetails(
                $"{accountId} O'Néill", $"{accountId}@example.com", PhoneNumber: null, UsesSecondFactor: true,
                [new AccountConsent("PrivacyNotice", "2026-06-01", new DateTimeOffset(2026, 6, 2, 9, 30, 0, TimeSpan.Zero))]);
    }

    public List<string> Deleted { get; } = [];
    public bool IsUnreachable { get; set; }

    public Task DeleteAsync(string accountId, CancellationToken cancellationToken)
    {
        if (IsUnreachable)
            throw new HttpRequestException("The sign-in server can't be reached.");

        Deleted.Add(accountId);
        return Task.CompletedTask;
    }
}

/// <summary>Stands in for SMTP delivery in API tests.</summary>
internal sealed class FakeEmailSender : IApiEmailSender
{
    public bool IsConfigured { get; set; } = true;
    public bool IsFailing { get; set; }
    public List<ApiEmailMessage> Sent { get; } = [];

    /// <summary>What happens elsewhere while an email is on its way.</summary>
    public Func<Task>? WhileSending { get; set; }

    public async Task SendAsync(ApiEmailMessage message, CancellationToken cancellationToken)
    {
        if (IsFailing)
            throw new IOException("SMTP server is down.");

        if (WhileSending is { } happens)
            await happens();
        Sent.Add(message);
    }
}
