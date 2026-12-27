using CoopMarket.Admin.IntegrationTests.Infrastructure;
using CoopMarket.Data;
using CoopMarket.Services.AuditLogs;
using CoopMarket.Services.Users;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace CoopMarket.Admin.IntegrationTests.AuditLogs;

public class EfAdminAuditStoreTests(AdminWebFactory factory) : IClassFixture<AdminWebFactory>
{
    [Fact]
    public async Task Should_PersistActorAndOutcomeAcrossScopes_When_WritingAuditEntry()
    {
        var record = new AuditLogRecord(new DateTime(2026, 12, 20, 12, 0, 0, DateTimeKind.Utc),
            "trace", UserId.Create("user-42"), "Alice", null, AuditCategory.Client, AuditAction.Create,
            AuditOutcome.Succeeded, AuditReasonCode.Succeeded, true, "client-id", "Client", null, null, "Created");
        await factory.RunInScopeAsync(sp => sp.GetRequiredService<IAdminAuditStore>().WriteAsync(record));
        await factory.RunInScopeAsync(async sp =>
        {
            var entry = await sp.GetRequiredService<ApplicationDbContext>().AuditLogEntries.SingleAsync();
            Assert.Equal("user-42", entry.ActorSubjectId);
            Assert.Equal("Alice", entry.ActorName);
            Assert.Equal("client-id", entry.TargetId);
            Assert.Equal(AuditOutcome.Succeeded, entry.Outcome);
            Assert.Equal("trace", entry.CorrelationId);
            Assert.True(entry.IsSuccess);
        });
    }
}

public class EfAdminAuditStoreTargetNameClampingTests(AdminWebFactory factory) : IClassFixture<AdminWebFactory>
{
    [Fact]
    public async Task Should_ClampTargetNameTo450Characters_When_TargetNameExceedsLimit()
    {
        string longTargetName = "/Admin/Clients/Details/" + new string('z', 577);
        Assert.Equal(600, longTargetName.Length);

        var record = new AuditLogRecord(new DateTime(2026, 12, 20, 12, 0, 0, DateTimeKind.Utc),
            "trace-long", UserId.Create("user-42"), "", null, AuditCategory.Access, AuditAction.OpenPage,
            AuditOutcome.Denied, AuditReasonCode.MissingPermission, false, null, longTargetName, null, null, "Refused GET request");

        await factory.RunInScopeAsync(sp => sp.GetRequiredService<IAdminAuditStore>().WriteAsync(record));
        await factory.RunInScopeAsync(async sp =>
        {
            AuditLogEntry entry = await sp.GetRequiredService<ApplicationDbContext>().AuditLogEntries
                .SingleAsync(e => e.CorrelationId == "trace-long");
            Assert.Equal(AuditLogEntry.MaxTargetNameLength, entry.TargetName?.Length);
            Assert.Equal(longTargetName[..AuditLogEntry.MaxTargetNameLength], entry.TargetName);
        });
    }
}
