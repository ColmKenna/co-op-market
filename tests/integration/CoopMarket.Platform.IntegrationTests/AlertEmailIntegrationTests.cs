using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using CoopMarket.Api.Modules.Alerts;
using CoopMarket.Api.Modules.Alerts.Data;
using Microsoft.EntityFrameworkCore;

namespace CoopMarket.Platform.IntegrationTests;

/// <summary>Alert email queueing, optional group preferences, mandatory emails, retries, and privacy guarantees.</summary>
[Collection(SqlServerCollection.Name)]
public sealed class AlertEmailIntegrationTests(SqlServerFixture sqlServer) : LadderTests(sqlServer)
{
    [Fact]
    public async Task Should_DefaultAllEmailGroupsToOn_And_SendEnabledAlertEmail()
    {
        JsonElement defaults = await Alice.GetFromJsonAsync<JsonElement>("/api/v1/alerts/email-preferences");
        Assert.True(defaults.GetProperty("requestsAndMessages").GetBoolean());
        Assert.True(defaults.GetProperty("loansAndReturns").GetBoolean());
        Assert.True(defaults.GetProperty("reviewsAndVouches").GetBoolean());
        Assert.True(defaults.GetProperty("reportsAndClaims").GetBoolean());
        Assert.True(defaults.GetProperty("business").GetBoolean());

        Assert.Equal(HttpStatusCode.NoContent, await AskAsync(Bob));
        await RunDispatcherAsync();

        var sent = Assert.Single(EmailSender.Sent);
        Assert.Equal("alice@example.com", sent.To);
        Assert.Contains("Bobby asked for your listing: Ladder", sent.Subject);
        Assert.Contains($"/requests/{RequestId}", sent.Body);
        Assert.Contains("/account/notifications", sent.Body);
        Assert.Equal(0, await WithAsync<AlertsDbContext, int>(db => db.EmailQueue.CountAsync()));
    }

    [Fact]
    public async Task Should_SuppressOnlyDisabledGroup_And_StillCreateInAppAlert()
    {
        using HttpResponseMessage save = await Alice.PutAsJsonAsync(
            "/api/v1/alerts/email-preferences",
            new
            {
                requestsAndMessages = false,
                loansAndReturns = true,
                reviewsAndVouches = true,
                reportsAndClaims = true,
                business = true
            });
        Assert.Equal(HttpStatusCode.OK, save.StatusCode);

        // RequestReceived (RequestsAndMessages) is suppressed from email but still appears in-app.
        Assert.Equal(HttpStatusCode.NoContent, await AskAsync(Bob));
        Assert.Equal(HttpStatusCode.NoContent, await AnswerAsync(Alice, accept: true));

        // Queue a LoansAndReturns alert for Alice to prove other groups still send.
        Guid aliceId = await MemberIdAsync(Alice);
        await QueueAlertAsync(aliceId, AlertKind.ItemReturned, RequestId, "Ladder");
        await RunDispatcherAsync();

        Assert.Contains(await AlertsAsync(Alice), alert => Read(alert).Item1 == "RequestReceived");
        Assert.Equal("alice@example.com", Assert.Single(EmailSender.Sent, email => email.To == "alice@example.com").To);
        Assert.Contains(EmailSender.Sent, email => email.To == "alice@example.com" && email.Subject.Contains("confirmed that it is back"));
        Assert.Contains(EmailSender.Sent, email => email.To == "bob@example.com" && email.Subject.Contains("said yes to your request"));
        Assert.Equal(0, await WithAsync<AlertsDbContext, int>(db => db.EmailQueue.CountAsync()));
    }

    [Fact]
    public async Task Should_AlwaysSendMandatoryEmails_EvenWhenAllOptionalGroupsAreOff()
    {
        using HttpResponseMessage save = await Alice.PutAsJsonAsync(
            "/api/v1/alerts/email-preferences",
            new
            {
                requestsAndMessages = false,
                loansAndReturns = false,
                reviewsAndVouches = false,
                reportsAndClaims = false,
                business = false
            });
        Assert.Equal(HttpStatusCode.OK, save.StatusCode);

        Guid aliceId = await MemberIdAsync(Alice);
        await QueueAlertAsync(aliceId, AlertKind.RequestReceived, RequestId, "Ladder");
        await QueueAlertAsync(aliceId, AlertKind.AccountSuspended, aliceId, "");
        await QueueAlertAsync(aliceId, AlertKind.DataDownloaded, aliceId, "");
        await RunDispatcherAsync();

        Assert.Equal(2, EmailSender.Sent.Count);
        Assert.Contains(EmailSender.Sent, email => email.To == "alice@example.com" && email.Subject.Contains("Account was suspended", StringComparison.OrdinalIgnoreCase));
        Assert.Contains(EmailSender.Sent, email => email.To == "alice@example.com" && email.Subject.Contains("copy of your data", StringComparison.OrdinalIgnoreCase));
        Assert.All(EmailSender.Sent, email => Assert.Contains("/account/notifications", email.Body));
        Assert.Equal(0, await WithAsync<AlertsDbContext, int>(db => db.EmailQueue.CountAsync()));
    }

    [Fact]
    public async Task Should_RetryTransientFailures_And_DropAfterMaxAttempts()
    {
        Assert.Equal(HttpStatusCode.NoContent, await AskAsync(Bob));
        EmailSender.IsFailing = true;

        // First failure schedules retry 5 minutes out.
        await RunDispatcherAsync();
        Assert.Empty(EmailSender.Sent);
        QueuedAlertEmail queued = await WithAsync<AlertsDbContext, QueuedAlertEmail>(db => db.EmailQueue.AsNoTracking().SingleAsync());
        Assert.Equal(1, queued.Attempts);
        Assert.True(queued.DueAtUtc > Clock.GetUtcNow());

        // Not retried before DueAtUtc.
        await RunDispatcherAsync();
        Assert.Equal(1, await WithAsync<AlertsDbContext, int>(db => db.EmailQueue.Select(item => item.Attempts).SingleAsync()));

        // Exhaust remaining attempts until dropped at MaxAttempts (5).
        for (int attempt = 2; attempt <= AlertEmailDispatcher.MaxAttempts; attempt++)
        {
            // Run one dispatcher at the exact due time. Advance would also wake the minute job.
            Clock.AdjustTime(queued.DueAtUtc);
            await RunDispatcherAsync();
            if (attempt < AlertEmailDispatcher.MaxAttempts)
            {
                queued = await WithAsync<AlertsDbContext, QueuedAlertEmail>(db => db.EmailQueue.AsNoTracking().SingleAsync());
                Assert.Equal(attempt, queued.Attempts);
                Assert.True(queued.DueAtUtc > Clock.GetUtcNow());
            }
        }

        Assert.Empty(EmailSender.Sent);
        Assert.Equal(0, await WithAsync<AlertsDbContext, int>(db => db.EmailQueue.CountAsync()));
    }

    [Fact]
    public async Task Should_AllowSuspendedMemberToUpdateEmailPreferences()
    {
        Guid aliceId = await MemberIdAsync(Alice);
        HttpClient admin = SignInAs("root", "SysAdmin");
        Assert.Equal(HttpStatusCode.NoContent, await StatusOfAsync(admin.PutAsJsonAsync(
            $"/api/v1/suspensions/{Guid.NewGuid()}", new { memberId = aliceId, reason = "Reviewing account" })));

        using HttpResponseMessage save = await Alice.PutAsJsonAsync(
            "/api/v1/alerts/email-preferences",
            new
            {
                requestsAndMessages = false,
                loansAndReturns = true,
                reviewsAndVouches = false,
                reportsAndClaims = true,
                business = false
            });

        Assert.Equal(HttpStatusCode.OK, save.StatusCode);
        JsonElement body = await save.Content.ReadFromJsonAsync<JsonElement>();
        Assert.False(body.GetProperty("requestsAndMessages").GetBoolean());
        Assert.True(body.GetProperty("loansAndReturns").GetBoolean());
    }

    [Fact]
    public async Task Should_NotStoreEmailAddressesInAlertsEmailQueue()
    {
        List<string> columns = await WithAsync<AlertsDbContext, List<string>>(db => db.Database.SqlQueryRaw<string>(
            """
            SELECT COLUMN_NAME AS Value
            FROM INFORMATION_SCHEMA.COLUMNS
            WHERE TABLE_SCHEMA = 'alerts' AND TABLE_NAME = 'EmailQueue'
            """).ToListAsync());

        Assert.DoesNotContain(columns, column => column.Contains("email", StringComparison.OrdinalIgnoreCase));
        Assert.DoesNotContain(columns, column => column.Contains("address", StringComparison.OrdinalIgnoreCase));
    }

    private async Task QueueAlertAsync(Guid memberId, AlertKind kind, Guid subjectId, string title) =>
        await WithAsync<AlertInbox, int>(async inbox =>
        {
            await inbox.ReceiveAsync(
                new OutgoingAlert
                {
                    AlertId = Guid.NewGuid(),
                    MemberId = memberId,
                    Kind = kind,
                    SubjectId = subjectId,
                    Title = title,
                    CreatedAtUtc = Clock.GetUtcNow()
                },
                CancellationToken.None);
            return 0;
        });

    private Task RunDispatcherAsync() =>
        WithAsync<AlertEmailDispatcher, int>(async dispatcher =>
        {
            await dispatcher.SendWaitingAsync(CancellationToken.None);
            return 0;
        });

    private static async Task<Guid> MemberIdAsync(HttpClient client)
    {
        using HttpResponseMessage response = await client.PutAsJsonAsync("/api/v1/members/me", new { displayName = "Ignored" });
        return (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();
    }
}
