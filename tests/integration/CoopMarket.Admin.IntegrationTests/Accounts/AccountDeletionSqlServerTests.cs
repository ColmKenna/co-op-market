using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using CoopMarket.Accounts;
using CoopMarket.Admin.IntegrationTests.Infrastructure;
using CoopMarket.Data;
using CoopMarket.Email;
using CoopMarket.Services.AuditLogs;
using Duende.IdentityServer.EntityFramework.DbContexts;
using Duende.IdentityServer.EntityFramework.Entities;
using Duende.IdentityServer.EntityFramework.Mappers;
using Duende.IdentityServer.Models;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Time.Testing;

namespace CoopMarket.Admin.IntegrationTests.Accounts;

/// <summary>Covers deleting an account for another server. It needs the real database for its trigger and transaction.</summary>
[Collection(Task02SqlServerCollection.Name)]
public sealed class AccountDeletionSqlServerTests : IAsyncLifetime
{
    private const string Secret = "a secret for tests";
    private const string Password = "Password123!";

    private readonly string _run = Guid.NewGuid().ToString("N");
    private readonly UnreliableMailbox _mailbox = new();
    private readonly Task02SqlServerFactory _sqlServer;
    private readonly WebApplicationFactory<Program> _site;

    public AccountDeletionSqlServerTests(Task02SqlServerFactory sqlServer)
    {
        _sqlServer = sqlServer;
        _sqlServer.BackChannelLogout.Reset();
        _site = sqlServer.WithWebHostBuilder(builder =>
        {
            builder.UseSetting("Email:Host", "smtp.example.com");
            builder.UseSetting("Email:FromAddress", "accounts@example.com");
            builder.UseSetting("Accounts:ApplicationName", "coop-market");
            builder.ConfigureTestServices(services => services.AddSingleton<IEmailTransport>(_mailbox));
        });
    }

    private string Email => $"{_run}@example.com";
    private string FullName => $"Mary {_run}";

    public async Task InitializeAsync()
    {
        await RunAsync<ConfigurationDbContext>(async configuration =>
        {
            foreach (string scope in new[] { AccountDeletionEndpointScope, "api" })
                if (!await configuration.ApiScopes.AnyAsync(existing => existing.Name == scope))
                    configuration.ApiScopes.Add(new Duende.IdentityServer.Models.ApiScope(scope).ToEntity());
            configuration.Clients.AddRange(
                new SeedServiceSpec(ClientId("api"), Secret).ToClient().ToEntity(),
                NewClient("other", GrantTypes.ClientCredentials, "api"),
                NewClient("person", GrantTypes.ResourceOwnerPassword, AccountDeletionEndpointScope));
            await configuration.SaveChangesAsync();
        });
        await RunAsync<DeletionNoticeSender>(sender => sender.SendWaitingAsync(CancellationToken.None));
        _mailbox.Sent.Clear();
    }

    public async Task DisposeAsync() => await _site.DisposeAsync();

    [Fact]
    public async Task Should_LeaveNothingButTheHistoryWithoutNames_And_SendOneEmail()
    {
        string id = await CreateMemberAsync();
        await RunAsync<ApplicationDbContext>(async db =>
        {
            db.AuditLogEntries.AddRange(
                Entry(actorId: id, actorName: Email, ipAddress: "10.0.0.1"),
                Entry(targetId: id, targetName: Email, details: $"Unlocked user '{Email}'"),
                Entry(targetId: id, targetName: "an-older-name", details: "Unlocked user 'an-older-name'"),
                Entry(targetId: Email, targetName: Email, details: "User creation validation failed."),
                Entry(targetId: "someone-else", targetName: "someone@example.com", details: "Unlocked user 'someone@example.com'"));
            await db.SaveChangesAsync();
        });
        await AddGrantAsync(id);
        Assert.NotEmpty(await FindTablesWithAsync(FullName));

        Assert.Equal(HttpStatusCode.NoContent, await DeleteAsync(id));

        Assert.Empty(await FindTablesWithAsync(FullName));
        Assert.Empty(await FindTablesWithAsync("an-older-name"));
        Assert.Equal(["DeletionNotices"], await FindTablesWithAsync(Email));
        Assert.Equal(["AuditLogEntries"], await FindTablesWithAsync(id));
        Assert.Empty(_mailbox.Sent);
        Assert.Contains(_sqlServer.BackChannelLogout.Calls, call => call.SubjectId == id && call.ClientIds.Contains("website"));

        await SendNoticesAsync();
        Assert.Equal(HttpStatusCode.NoContent, await DeleteAsync(id));
        await SendNoticesAsync();

        EmailMessage email = Assert.Single(_mailbox.Sent);
        Assert.Equal((Email, "Your coop-market account is deleted"), (email.To, email.Subject));
        Assert.Empty(await FindTablesWithAsync(Email));
        await RunAsync<ApplicationDbContext>(async db =>
        {
            List<AuditLogEntry> history = await db.AuditLogEntries.AsNoTracking()
                .Where(entry => entry.CorrelationId == _run).OrderBy(entry => entry.Id).ToListAsync();
            Assert.Equal(5, history.Count);
            Assert.Equal((id, "Deleted account", null), (history[0].ActorSubjectId, history[0].ActorName, history[0].IpAddress));
            Assert.All(history[1..3], entry =>
                Assert.Equal((id, "Deleted account", "Unlocked user 'Deleted account'"), (entry.TargetId, entry.TargetName, entry.Details)));
            Assert.Equal(("Deleted account", "Deleted account"), (history[3].TargetId, history[3].TargetName));
            Assert.Equal("Unlocked user 'someone@example.com'", history[4].Details);
            Assert.Equal("Account deleted at its owner's request", (await db.AuditLogEntries.AsNoTracking()
                .SingleAsync(entry => entry.TargetId == id && entry.Action == AuditAction.DeleteUser.Value)).Details);
        });

        using var browser = new Browser(CreateClient());
        await browser.SignInAsync(Email);
        Assert.Contains("Wrong email or password", browser.Text);
        Assert.NotEqual(id, await CreateMemberAsync()); // the same address, as someone new
    }

    /// <summary>
    ///     Every table of the sign-in server. Before you add one here, decide what deleting an account does to it, and
    ///     whether <c>AccountDetailsEndpoint</c> has to add it to the copy that people can download.
    /// </summary>
    [Fact]
    public async Task Should_KnowEveryTable()
    {
        await RunAsync<ApplicationDbContext>(async db => Assert.Equal(
            [
                "AspNetRoleClaims", "AspNetRoles", // hold no accounts
                "AspNetUserClaims", "AspNetUserLogins", "AspNetUserRoles", "AspNetUserTokens", "AspNetUsers", // deleted
                "AuditLogEntries", // stay, without the name
                "ConsentRecords", // deleted
                "DataProtectionKeys", // hold no accounts
                "DeletionNotices", // deleted once the email is sent
                "SecretRevealRecords", // only administrators have them
                "__EFMigrationsHistory"
            ],
            await TablesOf(db).ToListAsync()));
        await RunAsync<PersistedGrantDbContext>(async db => Assert.Equal(
            [
                "DeviceCodes", // expire within minutes
                "Keys", // hold no accounts
                "PersistedGrants", // deleted
                "PushedAuthorizationRequests", // expire within minutes
                "SamlLogoutSessionRequestIndices", "SamlLogoutSessions", "SamlSigninStates", // unused
                "ServerSideSessions", // unused, because sessions are kept in cookies
                "__EFMigrationsHistory"
            ],
            await TablesOf(db).ToListAsync()));
    }

    [Theory]
    [InlineData(null, HttpStatusCode.Unauthorized)]
    [InlineData("other", HttpStatusCode.Unauthorized)] // may do something else
    [InlineData("person", HttpStatusCode.Forbidden)] // belongs to a member
    public async Task Should_RefuseEveryoneButTheServerThatMayDeleteAccounts(string? client, HttpStatusCode expected)
    {
        string id = await CreateMemberAsync();

        Assert.Equal(expected, await DeleteAsync(id, client));

        Assert.True(await ExistsAsync(id));
    }

    [Theory]
    [InlineData("SysAdmin")]
    [InlineData("Moderator")]
    public async Task Should_KeepStaff_UntilTheirRoleIsRemoved(string role)
    {
        string id = await CreateMemberAsync();
        await RunAsync<IServiceProvider>(async services =>
        {
            var roles = services.GetRequiredService<RoleManager<IdentityRole>>();
            if (!await roles.RoleExistsAsync(role))
                await roles.CreateAsync(new IdentityRole(role));
            var users = services.GetRequiredService<UserManager<ApplicationUser>>();
            await users.AddToRoleAsync((await users.FindByIdAsync(id))!, role);
        });

        Assert.Equal(HttpStatusCode.Conflict, await DeleteAsync(id));
        Assert.True(await ExistsAsync(id));

        await RunAsync<UserManager<ApplicationUser>>(async users =>
            await users.RemoveFromRoleAsync((await users.FindByIdAsync(id))!, role));
        Assert.Equal(HttpStatusCode.NoContent, await DeleteAsync(id));
        Assert.False(await ExistsAsync(id));
    }

    [Fact]
    public async Task Should_TryTheEmailAgain_And_ForgetAnAddressThatNeverWorks()
    {
        _mailbox.IsDown = true;
        Assert.Equal(HttpStatusCode.NoContent, await DeleteAsync(await CreateMemberAsync()));
        await SendNoticesAsync();
        Assert.Equal(["DeletionNotices"], await FindTablesWithAsync(Email));

        _mailbox.IsDown = false;
        await SendNoticesAsync(); // it isn't due yet
        Assert.Empty(_mailbox.Sent);
        await MoveNoticesAsync(TimeSpan.FromMinutes(11));
        await SendNoticesAsync();
        Assert.Single(_mailbox.Sent);
        Assert.Empty(await FindTablesWithAsync(Email));

        _mailbox.IsDown = true;
        Assert.Equal(HttpStatusCode.NoContent, await DeleteAsync(await CreateMemberAsync()));
        await MoveNoticesAsync(TimeSpan.FromDays(8));
        await SendNoticesAsync();
        Assert.Empty(await FindTablesWithAsync(Email));
        Assert.Single(_mailbox.Sent);
    }

    [Fact]
    public async Task Should_NotSendTheEmailAgain_When_TheServerStopsHalfway()
    {
        FakeTimeProvider clock = NewClock();
        using var sender = ActivatorUtilities.CreateInstance<DeletionNoticeSender>(_site.Services, clock);
        string[] addresses = await AddNoticesAsync(clock);
        using var stop = new CancellationTokenSource();
        _mailbox.WhileSending = stop.CancelAsync;

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => sender.SendWaitingAsync(stop.Token));
        _mailbox.WhileSending = null;
        clock.Advance(TimeSpan.FromMinutes(11));
        await sender.SendWaitingAsync(CancellationToken.None);

        Assert.Equal(addresses, _mailbox.Sent.Select(email => email.To).Order());
    }

    [Fact]
    public async Task Should_KeepAnEmailFromOtherServers_When_TheEmailsBeforeItTookLong()
    {
        FakeTimeProvider clock = NewClock();
        using var sender = ActivatorUtilities.CreateInstance<DeletionNoticeSender>(_site.Services, clock);
        string[] addresses = await AddNoticesAsync(clock);
        _mailbox.WhileSending = () =>
        {
            clock.Advance(TimeSpan.FromMinutes(20));
            _mailbox.WhileSending = () =>
            {
                _mailbox.WhileSending = null;
                return sender.SendWaitingAsync(CancellationToken.None); // another server, while the second email is on its way
            };
            return Task.CompletedTask;
        };

        await sender.SendWaitingAsync(CancellationToken.None);

        Assert.Equal(addresses, _mailbox.Sent.Select(email => email.To).Order());
    }

    private static FakeTimeProvider NewClock() => new(new DateTimeOffset(2026, 1, 15, 12, 0, 0, TimeSpan.Zero));

    /// <returns>The two addresses that have to hear that their account is deleted.</returns>
    private async Task<string[]> AddNoticesAsync(TimeProvider clock)
    {
        DateTime dueAtUtc = clock.GetUtcNow().UtcDateTime;
        string[] addresses = [$"a-{Email}", $"b-{Email}"];
        await RunAsync<ApplicationDbContext>(db =>
        {
            db.DeletionNotices.AddRange(addresses.Select(address =>
                new DeletionNotice { Email = address, CreatedAtUtc = dueAtUtc, DueAtUtc = dueAtUtc }));
            return db.SaveChangesAsync();
        });
        return addresses;
    }

    [Fact]
    public async Task Should_KeepTheAccount_When_SomethingFailsHalfway()
    {
        string id = await CreateMemberAsync();
        await RunAsync<ApplicationDbContext>(db => db.Database.ExecuteSqlRawAsync(
            "EXEC(N'CREATE TRIGGER [FailDeletion] ON [AspNetUsers] AFTER DELETE AS THROW 50000, ''Failed'', 1;')"));
        try
        {
            Assert.Equal(HttpStatusCode.InternalServerError, await DeleteAsync(id));
        }
        finally
        {
            await RunAsync<ApplicationDbContext>(db => db.Database.ExecuteSqlRawAsync("DROP TRIGGER [FailDeletion]"));
        }

        Assert.True(await ExistsAsync(id));
        Assert.DoesNotContain("DeletionNotices", await FindTablesWithAsync(Email));
        Assert.Equal(HttpStatusCode.NoContent, await DeleteAsync(id));
        Assert.False(await ExistsAsync(id));
    }

    [Fact]
    public async Task Should_RedactDistinctUserNameAndEmailTargets_When_UserNameDiffersFromEmail()
    {
        string distinctUserName = $"member-{_run}";
        var user = new ApplicationUser
        {
            UserName = distinctUserName,
            Email = Email,
            EmailConfirmed = true,
            FullName = FullName
        };
        await RunAsync<AccountRegistration>(async registration =>
            Assert.True((await registration.CreateAsync(user, $"Moll {FullName}", Password, CancellationToken.None)).Succeeded));

        await RunAsync<ApplicationDbContext>(async db =>
        {
            db.AuditLogEntries.AddRange(
                Entry(targetId: distinctUserName, targetName: distinctUserName, details: "User creation validation failed."),
                Entry(targetId: Email, targetName: Email, details: $"Lookup for '{Email}'"),
                Entry(targetId: user.Id, targetName: "prior-handle", details: "Renamed 'prior-handle'"));
            await db.SaveChangesAsync();
        });

        Assert.Equal(HttpStatusCode.NoContent, await DeleteAsync(user.Id));

        await RunAsync<ApplicationDbContext>(async db =>
        {
            List<AuditLogEntry> history = await db.AuditLogEntries.AsNoTracking()
                .Where(entry => entry.CorrelationId == _run)
                .OrderBy(entry => entry.Id)
                .ToListAsync();
            Assert.Equal(3, history.Count);
            Assert.Equal(("Deleted account", "Deleted account"), (history[0].TargetId, history[0].TargetName));
            Assert.Equal(("Deleted account", "Deleted account", "Lookup for 'Deleted account'"),
                (history[1].TargetId, history[1].TargetName, history[1].Details));
            Assert.Equal((user.Id, "Deleted account", "Renamed 'Deleted account'"),
                (history[2].TargetId, history[2].TargetName, history[2].Details));
        });
    }

    private const string AccountDeletionEndpointScope = "accounts.delete";

    private string ClientId(string name) => $"{name}-{_run}";

    private Duende.IdentityServer.EntityFramework.Entities.Client NewClient(string name, ICollection<string> grantTypes, string scope) =>
        new Duende.IdentityServer.Models.Client
        {
            ClientId = ClientId(name),
            AllowedGrantTypes = grantTypes,
            ClientSecrets = { new Duende.IdentityServer.Models.Secret(Secret.Sha256()) },
            AllowedScopes = { scope }
        }.ToEntity();

    private AuditLogEntry Entry(
        string actorId = "admin", string actorName = "admin@example.com", string? ipAddress = null, string? targetId = null,
        string? targetName = null, string? details = null) => new()
    {
        Timestamp = DateTime.UtcNow, CorrelationId = _run, ActorSubjectId = actorId, ActorName = actorName, IpAddress = ipAddress,
        Category = "User", Action = "Unlock", ReasonCode = "Succeeded", TargetId = targetId, TargetName = targetName, Details = details
    };

    private async Task RunAsync<TService>(Func<TService, Task> action) where TService : notnull
    {
        await using AsyncServiceScope scope = _site.Services.CreateAsyncScope();
        await action(scope.ServiceProvider.GetRequiredService<TService>());
    }

    private HttpClient CreateClient() => _site.CreateClient(new WebApplicationFactoryClientOptions
    {
        BaseAddress = new Uri("https://localhost"),
        AllowAutoRedirect = false
    });

    /// <returns>The account.</returns>
    private async Task<string> CreateMemberAsync()
    {
        var user = new ApplicationUser { UserName = Email, Email = Email, EmailConfirmed = true, FullName = FullName };
        await RunAsync<IServiceProvider>(async services =>
        {
            Assert.True((await services.GetRequiredService<AccountRegistration>()
                .CreateAsync(user, $"Moll {FullName}", Password, CancellationToken.None)).Succeeded);
            Assert.True((await services.GetRequiredService<UserManager<ApplicationUser>>()
                .ResetAuthenticatorKeyAsync(user)).Succeeded);
        });
        return user.Id;
    }

    private Task AddGrantAsync(string id) => RunAsync<PersistedGrantDbContext>(async db =>
    {
        db.PersistedGrants.Add(new Duende.IdentityServer.EntityFramework.Entities.PersistedGrant
        {
            Key = _run, Type = "refresh_token", SubjectId = id, ClientId = "website", CreationTime = DateTime.UtcNow, Data = FullName
        });
        await db.SaveChangesAsync();
    });

    private async Task<bool> ExistsAsync(string id)
    {
        bool exists = false;
        await RunAsync<ApplicationDbContext>(async db => exists = await db.Users.AnyAsync(user => user.Id == id));
        return exists;
    }

    private async Task<HttpStatusCode> DeleteAsync(string id, string? client = "api")
    {
        using HttpClient http = CreateClient();
        if (client is not null)
        {
            var form = new Dictionary<string, string>
            {
                ["client_id"] = ClientId(client), ["client_secret"] = Secret,
                ["grant_type"] = client == "person" ? "password" : "client_credentials"
            };
            if (client == "person")
                (form["username"], form["password"]) = (Email, Password);
            using HttpResponseMessage response = await http.PostAsync("/connect/token", new FormUrlEncodedContent(form));
            response.EnsureSuccessStatusCode();
            string token = (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("access_token").GetString()!;
            http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
        }

        using HttpResponseMessage answer = await http.DeleteAsync($"/api/accounts/{id}");
        return answer.StatusCode;
    }

    private Task SendNoticesAsync() =>
        RunAsync<DeletionNoticeSender>(sender => sender.SendWaitingAsync(CancellationToken.None));

    /// <summary>Makes them look older.</summary>
    private Task MoveNoticesAsync(TimeSpan age) => RunAsync<ApplicationDbContext>(async db =>
    {
        foreach (DeletionNotice notice in await db.DeletionNotices.AsNoTracking().ToListAsync())
            await db.DeletionNotices.Where(row => row.Id == notice.Id).ExecuteUpdateAsync(update => update
                .SetProperty(row => row.CreatedAtUtc, notice.CreatedAtUtc - age)
                .SetProperty(row => row.DueAtUtc, notice.DueAtUtc - age));
    });

    private static IQueryable<string> TablesOf(DbContext db) => db.Database.SqlQuery<string>(
        $"SELECT TABLE_NAME AS Value FROM INFORMATION_SCHEMA.TABLES WHERE TABLE_TYPE = 'BASE TABLE' ORDER BY TABLE_NAME COLLATE Latin1_General_BIN2");

    /// <returns>Every table with this text in any column.</returns>
    private async Task<string[]> FindTablesWithAsync(string text)
    {
        List<string> found = [];
        await RunAsync<ApplicationDbContext>(async db => found.AddRange(await SearchAsync(db, text)));
        await RunAsync<PersistedGrantDbContext>(async db => found.AddRange(await SearchAsync(db, text)));
        return [.. found.Distinct().Order()];
    }

    private static async Task<List<string>> SearchAsync(DbContext db, string text)
    {
        List<string> queries = await db.Database.SqlQuery<string>(
            $"""
             SELECT 'SELECT ''' + c.TABLE_NAME + ''' AS Value FROM ' + QUOTENAME(c.TABLE_SCHEMA) + '.' + QUOTENAME(c.TABLE_NAME)
                 + ' WHERE CHARINDEX(@p0, ' + QUOTENAME(c.COLUMN_NAME) + ') > 0' AS Value
             FROM INFORMATION_SCHEMA.COLUMNS c JOIN INFORMATION_SCHEMA.TABLES t
                 ON t.TABLE_SCHEMA = c.TABLE_SCHEMA AND t.TABLE_NAME = c.TABLE_NAME AND t.TABLE_TYPE = 'BASE TABLE'
             WHERE c.DATA_TYPE IN ('nvarchar', 'varchar', 'nchar', 'char')
             """).ToListAsync();
        return await db.Database.SqlQueryRaw<string>(string.Join(" UNION ", queries), text).ToListAsync();
    }

    private sealed class UnreliableMailbox : IEmailTransport
    {
        public List<EmailMessage> Sent { get; } = [];
        public bool IsDown { get; set; }

        /// <summary>What happens elsewhere while an email is on its way.</summary>
        public Func<Task>? WhileSending { get; set; }

        public async Task SendAsync(EmailMessage message, CancellationToken cancellationToken)
        {
            if (IsDown)
                throw new IOException("The mail server is down.");
            if (WhileSending is { } happens)
                await happens();
            Sent.Add(message);
        }
    }
}
