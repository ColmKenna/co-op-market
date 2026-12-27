using CoopMarket.Admin.IntegrationTests.Accounts;
using CoopMarket.Admin.IntegrationTests.Infrastructure;
using CoopMarket.Data;
using CoopMarket.Services.AuditLogs;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace CoopMarket.Admin.IntegrationTests.AuditLogs;

public sealed class RefusedPageAuditTests : IDisposable
{
    private const string Email = "alice@example.com";

    private readonly AccountSite _site = new();

    public void Dispose() => _site.Dispose();

    [Fact]
    public async Task Should_RecordTheRefusalWithoutPersonalDetails_When_AMemberOpensTheConsole()
    {
        await _site.CreateUserAsync(Email);
        using Browser browser = _site.OpenBrowser();
        await browser.SignInAsync(Email);
        Assert.Empty(await ReadEntriesAsync());

        await browser.OpenAsync("/Admin/Clients?Filter.Search=" + Email);

        Assert.Contains("does not have permission", browser.Text);
        AuditLogEntry entry = Assert.Single(await ReadEntriesAsync());
        Assert.Equal((await _site.FindAsync(Email))!.Id, entry.ActorSubjectId);
        Assert.Equal(("Access", "OpenPage", AuditOutcome.Denied, "MissingPermission"),
            (entry.Category, entry.Action, entry.Outcome, entry.ReasonCode));
        Assert.Equal("/Admin/Clients", entry.TargetName);
        Assert.Equal("Refused GET request", entry.Details);
        Assert.Empty(entry.ActorName);
        Assert.Null(entry.IpAddress);
    }

    [Fact]
    public async Task Should_ClampTargetNameTo450Characters_When_RefusedPathExceedsLimit()
    {
        await _site.CreateUserAsync(Email);
        using Browser browser = _site.OpenBrowser();
        await browser.SignInAsync(Email);
        Assert.Empty(await ReadEntriesAsync());

        string longPath = "/Admin/Clients/Details/" + new string('a', 577);
        Assert.Equal(600, longPath.Length);

        await browser.OpenAsync(longPath);

        Assert.Contains("does not have permission", browser.Text);
        AuditLogEntry entry = Assert.Single(await ReadEntriesAsync());
        Assert.Equal(AuditLogEntry.MaxTargetNameLength, entry.TargetName?.Length);
        Assert.Equal(longPath[..AuditLogEntry.MaxTargetNameLength], entry.TargetName);
        Assert.Equal("Refused GET request", entry.Details);
    }

    [Fact]
    public async Task Should_RecordNothing_When_AVisitorOpensTheConsole()
    {
        using Browser browser = _site.OpenBrowser();
        await browser.OpenAsync("/Admin/Clients");

        Assert.StartsWith("/Account/Login", browser.Location);
        Assert.Empty(await ReadEntriesAsync());
    }

    private Task<List<AuditLogEntry>> ReadEntriesAsync() =>
        _site.WithServiceAsync<ApplicationDbContext, List<AuditLogEntry>>(db => db.AuditLogEntries.ToListAsync());
}

[Collection(Task02SqlServerCollection.Name)]
public sealed class PermanentAuditLogSqlServerTests(Task02SqlServerFactory sqlServer)
{
    [Theory]
    [InlineData("UPDATE [AuditLogEntries] SET [ActorName] = 'bob' WHERE [CorrelationId] = {0}")]
    [InlineData("UPDATE [AuditLogEntries] SET [ActorName] = 'Deleted account', [Outcome] = 'Denied' WHERE [CorrelationId] = {0}")]
    [InlineData("UPDATE [AuditLogEntries] SET [TargetName] = 'bob' WHERE [CorrelationId] = {0}")]
    [InlineData("UPDATE [AuditLogEntries] SET [Details] = 'Deleted account' WHERE [CorrelationId] = {0}")]
    [InlineData("UPDATE [AuditLogEntries] SET [TargetId] = 'Deleted account' WHERE [CorrelationId] = {0}")]
    [InlineData("UPDATE [AuditLogEntries] SET [IpAddress] = '10.0.0.1' WHERE [CorrelationId] = {0}")]
    [InlineData("DELETE FROM [AuditLogEntries] WHERE [CorrelationId] = {0}")]
    public async Task Should_KeepTheEntry_When_SomethingTriesToChangeIt(string command)
    {
        string id = Guid.NewGuid().ToString();
        await sqlServer.RunInScopeAsync(async services =>
        {
            var db = services.GetRequiredService<ApplicationDbContext>();
            db.AuditLogEntries.Add(new AuditLogEntry
            {
                CorrelationId = id, ActorName = "alice", IpAddress = "10.0.0.2", TargetId = "7", TargetName = "carol", Details = "Unlocked user 'carol'"
            });
            await db.SaveChangesAsync();

            SqlException error = await Assert.ThrowsAsync<SqlException>(() => db.Database.ExecuteSqlRawAsync(command, id));

            Assert.Contains("permanent record", error.Message);
            Assert.Equal("alice", (await db.AuditLogEntries.AsNoTracking().SingleAsync(entry => entry.CorrelationId == id)).ActorName);
        });
    }

    [Fact]
    public async Task Should_PersistClampedTargetNameWithoutTruncationError_When_TargetNameExceeds450CharactersOnSqlServer()
    {
        string correlationId = Guid.NewGuid().ToString();
        string longPath = "/Admin/Clients/Details/" + new string('p', 577);
        Assert.Equal(600, longPath.Length);

        await sqlServer.RunInScopeAsync(async services =>
        {
            var store = services.GetRequiredService<IAdminAuditStore>();
            await store.WriteAsync(new AuditLogRecord(
                DateTime.UtcNow,
                correlationId,
                Services.Users.UserId.Create("member-1"),
                string.Empty,
                null,
                AuditCategory.Access,
                AuditAction.OpenPage,
                AuditOutcome.Denied,
                AuditReasonCode.MissingPermission,
                false,
                null,
                longPath,
                null,
                null,
                "Refused GET request"));

            var db = services.GetRequiredService<ApplicationDbContext>();
            AuditLogEntry entry = await db.AuditLogEntries.AsNoTracking()
                .SingleAsync(e => e.CorrelationId == correlationId);
            Assert.Equal(AuditLogEntry.MaxTargetNameLength, entry.TargetName?.Length);
            Assert.Equal(longPath[..AuditLogEntry.MaxTargetNameLength], entry.TargetName);
        });
    }
}
