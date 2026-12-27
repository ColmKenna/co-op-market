using CoopMarket.Accounts;
using CoopMarket.Configuration;
using CoopMarket.Data;
using CoopMarket.Services.AuditLogs;
using CoopMarket.Services.Users;
using Duende.IdentityServer.EntityFramework.DbContexts;
using Duende.IdentityServer.EntityFramework.Entities;
using Duende.IdentityServer.EntityFramework.Options;
using Microsoft.AspNetCore.Identity;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.Time.Testing;
using Moq;

namespace CoopMarket.Admin.UnitTests.Accounts;

public sealed class AccountDeletionTests : IDisposable
{
    private const string AccountId = "user-123";
    private const string OtherAccountId = "user-999";
    private const string AccountEmail = "member@example.com";
    private static readonly DateTimeOffset FixedUtcNow = new(2026, 8, 15, 10, 30, 0, TimeSpan.Zero);

    private readonly SqliteConnection _appConnection;
    private readonly ApplicationDbContext _db;
    private readonly SqliteConnection _grantConnection;
    private readonly PersistedGrantDbContext _grants;
    private readonly Mock<UserManager<ApplicationUser>> _users;
    private readonly Mock<IUserDetailsService> _userDetails = new();
    private readonly Mock<IAuditWriter> _audit = new();
    private readonly FakeTimeProvider _clock = new(FixedUtcNow);

    public AccountDeletionTests()
    {
        _appConnection = new SqliteConnection("DataSource=:memory:");
        _appConnection.Open();
        DbContextOptions<ApplicationDbContext> appOptions = new DbContextOptionsBuilder<ApplicationDbContext>()
            .UseSqlite(_appConnection)
            .Options;
        _db = new ApplicationDbContext(appOptions);
        _db.Database.EnsureCreated();

        _grantConnection = new SqliteConnection("DataSource=:memory:");
        _grantConnection.Open();
        DbContextOptions<PersistedGrantDbContext> grantOptions = new DbContextOptionsBuilder<PersistedGrantDbContext>()
            .UseSqlite(_grantConnection)
            .Options;
        _grants = new PersistedGrantDbContext(grantOptions)
        {
            StoreOptions = new OperationalStoreOptions()
        };
        _grants.Database.EnsureCreated();

        _users = new Mock<UserManager<ApplicationUser>>(
            Mock.Of<IUserStore<ApplicationUser>>(), null!, null!, null!, null!, null!, null!, null!, null!);
    }

    public void Dispose()
    {
        _db.Dispose();
        _appConnection.Dispose();
        _grants.Dispose();
        _grantConnection.Dispose();
    }

    [Fact]
    public async Task Should_DeletePersistedGrantsAndReturnDeleted_When_AccountDoesNotExist()
    {
        await SeedGrantsAsync(AccountId, OtherAccountId);
        _users.Setup(u => u.FindByIdAsync(AccountId)).ReturnsAsync((ApplicationUser?)null);

        AccountDeletionResult result = await CreateSut().DeleteAsync(AccountId, CancellationToken.None);

        Assert.Equal(AccountDeletionResult.Deleted, result);
        Assert.Equal([OtherAccountId], await GetGrantSubjectIdsAsync());
        _userDetails.Verify(
            s => s.RevokeUserAccessAsync(It.IsAny<UserActionContext>(), It.IsAny<CancellationToken>()),
            Times.Never);
        _audit.Verify(
            a => a.WriteAsync(It.IsAny<AdminAuditEvent>(), It.IsAny<CancellationToken>()),
            Times.Never);
        _users.Verify(u => u.DeleteAsync(It.IsAny<ApplicationUser>()), Times.Never);
    }

    [Theory]
    [InlineData(Config.SysAdminRole)]
    [InlineData(Config.ModeratorRole)]
    public async Task Should_ReturnIsStaffWithoutRevokingOrDeletingGrants_When_AccountIsStaffInitially(string staffRole)
    {
        ApplicationUser account = CreateUser();
        await SeedGrantsAsync(AccountId);
        _users.Setup(u => u.FindByIdAsync(AccountId)).ReturnsAsync(account);
        _users.Setup(u => u.IsInRoleAsync(account, It.IsAny<string>()))
            .ReturnsAsync((ApplicationUser _, string role) => role == staffRole);

        AccountDeletionResult result = await CreateSut().DeleteAsync(AccountId, CancellationToken.None);

        Assert.Equal(AccountDeletionResult.IsStaff, result);
        Assert.Equal([AccountId], await GetGrantSubjectIdsAsync());
        _userDetails.Verify(
            s => s.RevokeUserAccessAsync(It.IsAny<UserActionContext>(), It.IsAny<CancellationToken>()),
            Times.Never);
        _audit.Verify(
            a => a.WriteAsync(It.IsAny<AdminAuditEvent>(), It.IsAny<CancellationToken>()),
            Times.Never);
        _users.Verify(u => u.DeleteAsync(It.IsAny<ApplicationUser>()), Times.Never);
    }

    [Fact]
    public async Task Should_RevokeAccessWriteAuditAndDeleteGrants_When_AccountDisappearsBeforeTransaction()
    {
        ApplicationUser account = CreateUser();
        await SeedGrantsAsync(AccountId, OtherAccountId);
        _users.SetupSequence(u => u.FindByIdAsync(AccountId))
            .ReturnsAsync(account)
            .ReturnsAsync((ApplicationUser?)null);
        _users.Setup(u => u.IsInRoleAsync(account, It.IsAny<string>())).ReturnsAsync(false);

        AccountDeletionResult result = await CreateSut().DeleteAsync(AccountId, CancellationToken.None);

        Assert.Equal(AccountDeletionResult.Deleted, result);
        Assert.Equal([OtherAccountId], await GetGrantSubjectIdsAsync());
        Assert.Empty(await _db.DeletionNotices.AsNoTracking().ToListAsync());
        _userDetails.Verify(
            s => s.RevokeUserAccessAsync(new UserActionContext(UserId.Create(AccountId), null), It.IsAny<CancellationToken>()),
            Times.Once);
        _users.Verify(u => u.DeleteAsync(It.IsAny<ApplicationUser>()), Times.Never);
        _audit.Verify(
            a => a.WriteAsync(
                It.Is<AdminAuditEvent>(e =>
                    e.Category == AuditCategory.User &&
                    e.Action == AuditAction.DeleteUser &&
                    e.Outcome == AuditOutcome.Succeeded &&
                    e.TargetId == AccountId &&
                    e.TargetName == AuditLogEntry.DeletedAccount),
                It.IsAny<CancellationToken>()),
            Times.Once);
    }

    [Theory]
    [InlineData(Config.SysAdminRole)]
    [InlineData(Config.ModeratorRole)]
    public async Task Should_ReturnIsStaffWithoutAuditOrGrantDeletion_When_AccountPromotedBeforeTransaction(string staffRole)
    {
        ApplicationUser initial = CreateUser();
        ApplicationUser promoted = CreateUser();
        await SeedGrantsAsync(AccountId);
        _users.SetupSequence(u => u.FindByIdAsync(AccountId))
            .ReturnsAsync(initial)
            .ReturnsAsync(promoted);
        _users.Setup(u => u.IsInRoleAsync(initial, It.IsAny<string>())).ReturnsAsync(false);
        _users.Setup(u => u.IsInRoleAsync(promoted, It.IsAny<string>()))
            .ReturnsAsync((ApplicationUser _, string role) => role == staffRole);

        AccountDeletionResult result = await CreateSut().DeleteAsync(AccountId, CancellationToken.None);

        Assert.Equal(AccountDeletionResult.IsStaff, result);
        Assert.Equal([AccountId], await GetGrantSubjectIdsAsync());
        Assert.Empty(await _db.DeletionNotices.AsNoTracking().ToListAsync());
        _userDetails.Verify(
            s => s.RevokeUserAccessAsync(new UserActionContext(UserId.Create(AccountId), null), It.IsAny<CancellationToken>()),
            Times.Once);
        _users.Verify(u => u.DeleteAsync(It.IsAny<ApplicationUser>()), Times.Never);
        _audit.Verify(
            a => a.WriteAsync(It.IsAny<AdminAuditEvent>(), It.IsAny<CancellationToken>()),
            Times.Never);
    }

    [Fact]
    public async Task Should_ThrowInvalidOperationExceptionAndRollback_When_IdentityDeleteFails()
    {
        ApplicationUser account = CreateUser();
        await SeedGrantsAsync(AccountId);
        await SeedAuditEntryAsync(AccountId, AccountEmail);
        _users.Setup(u => u.FindByIdAsync(AccountId)).ReturnsAsync(account);
        _users.Setup(u => u.IsInRoleAsync(account, It.IsAny<string>())).ReturnsAsync(false);
        _users.Setup(u => u.DeleteAsync(account)).ReturnsAsync(IdentityResult.Failed(
            new IdentityError { Code = "ConcurrencyFailure", Description = "Conflict" },
            new IdentityError { Code = "DeleteBlocked", Description = "Blocked" }));

        InvalidOperationException ex = await Assert.ThrowsAsync<InvalidOperationException>(
            () => CreateSut(emailConfigured: true).DeleteAsync(AccountId, CancellationToken.None));

        Assert.Equal("The account was not deleted: ConcurrencyFailure, DeleteBlocked.", ex.Message);
        Assert.Empty(await _db.DeletionNotices.AsNoTracking().ToListAsync());
        AuditLogEntry entry = await _db.AuditLogEntries.AsNoTracking().SingleAsync();
        Assert.Equal(AccountEmail, entry.ActorName);
        Assert.Equal([AccountId], await GetGrantSubjectIdsAsync());
        _audit.Verify(
            a => a.WriteAsync(It.IsAny<AdminAuditEvent>(), It.IsAny<CancellationToken>()),
            Times.Never);
    }

    [Fact]
    public async Task Should_AnonymizeHistoryQueueNoticeAuditAndDeleteGrants_When_AccountIsDeleted()
    {
        ApplicationUser account = CreateUser();
        await SeedGrantsAsync(AccountId, OtherAccountId);
        await SeedAuditEntryAsync(AccountId, AccountEmail);
        _users.Setup(u => u.FindByIdAsync(AccountId)).ReturnsAsync(account);
        _users.Setup(u => u.IsInRoleAsync(account, It.IsAny<string>())).ReturnsAsync(false);
        _users.Setup(u => u.DeleteAsync(account))
            .Returns(async () =>
            {
                await _db.SaveChangesAsync();
                return IdentityResult.Success;
            });

        AccountDeletionResult result = await CreateSut(emailConfigured: true).DeleteAsync(AccountId, CancellationToken.None);

        Assert.Equal(AccountDeletionResult.Deleted, result);
        Assert.Equal([OtherAccountId], await GetGrantSubjectIdsAsync());
        DeletionNotice notice = await _db.DeletionNotices.AsNoTracking().SingleAsync();
        Assert.Equal(AccountEmail, notice.Email);
        Assert.Equal(FixedUtcNow.UtcDateTime, notice.CreatedAtUtc);
        Assert.Equal(FixedUtcNow.UtcDateTime, notice.DueAtUtc);
        AuditLogEntry entry = await _db.AuditLogEntries.AsNoTracking().SingleAsync();
        Assert.Equal(AuditLogEntry.DeletedAccount, entry.ActorName);
        Assert.Null(entry.IpAddress);
        _audit.Verify(
            a => a.WriteAsync(
                It.Is<AdminAuditEvent>(e =>
                    e.Category == AuditCategory.User &&
                    e.Action == AuditAction.DeleteUser &&
                    e.Outcome == AuditOutcome.Succeeded &&
                    e.ReasonCode == AuditReasonCode.Succeeded &&
                    e.TargetId == AccountId &&
                    e.TargetName == AuditLogEntry.DeletedAccount &&
                    e.Details == "Account deleted at its owner's request"),
                It.IsAny<CancellationToken>()),
            Times.Once);
    }

    private AccountDeletion CreateSut(bool emailConfigured = false)
    {
        EmailOptions emailOptions = emailConfigured
            ? new EmailOptions { Host = "smtp.example.com", FromAddress = "accounts@example.com" }
            : new EmailOptions();
        return new AccountDeletion(
            _db,
            _grants,
            _users.Object,
            _userDetails.Object,
            _audit.Object,
            Options.Create(emailOptions),
            _clock);
    }

    private static ApplicationUser CreateUser() => new()
    {
        Id = AccountId,
        UserName = AccountEmail,
        Email = AccountEmail
    };

    private async Task SeedGrantsAsync(params string[] subjectIds)
    {
        for (int i = 0; i < subjectIds.Length; i++)
            _grants.PersistedGrants.Add(new PersistedGrant
            {
                Key = $"grant-{i}-{subjectIds[i]}",
                Type = "refresh_token",
                SubjectId = subjectIds[i],
                ClientId = "website",
                CreationTime = FixedUtcNow.UtcDateTime,
                Data = "{}"
            });
        await _grants.SaveChangesAsync();
    }

    private async Task SeedAuditEntryAsync(string actorId, string actorName)
    {
        _db.AuditLogEntries.Add(new AuditLogEntry
        {
            Timestamp = FixedUtcNow.UtcDateTime,
            CorrelationId = "corr-1",
            ActorSubjectId = actorId,
            ActorName = actorName,
            IpAddress = "10.0.0.1",
            Category = "User",
            Action = "Unlock",
            ReasonCode = "Succeeded"
        });
        await _db.SaveChangesAsync();
    }

    private Task<List<string>> GetGrantSubjectIdsAsync() =>
        _grants.PersistedGrants.AsNoTracking().Select(g => g.SubjectId).ToListAsync();
}
