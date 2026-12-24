using System.Data.Common;
using CoopMarket.Data;
using CoopMarket.Data.Adapters;
using CoopMarket.Security;
using CoopMarket.Services;
using CoopMarket.Services.Roles;
using CoopMarket.Services.Users;
using Microsoft.AspNetCore.Identity;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Moq;

namespace CoopMarket.Admin.UnitTests.Data;

public class EfRoleAdministrationStoreTests
{
    [Fact]
    public async Task GetRolesAsync_MarksProtectedSysAdminRoleAndLeavesOtherRolesUnprotected()
    {
        await using TestFixture fixture = await TestFixture.CreateAsync();
        await fixture.SeedRoleAsync(ProtectedAdminRoles.SysAdmin);
        await fixture.SeedRoleAsync("Editor");

        ListResult<RoleListItem> result = await fixture.Store.GetRolesAsync(new ListQuery(null, Pagination.From(1, 20)));

        Assert.Equal(2, result.TotalCount);
        RoleListItem sysAdmin = Assert.Single(result.Items, r => r.Name == ProtectedAdminRoles.SysAdmin);
        RoleListItem editor = Assert.Single(result.Items, r => r.Name == "Editor");
        Assert.True(sysAdmin.IsProtected);
        Assert.False(editor.IsProtected);
    }

    [Fact]
    public async Task CreateRoleAsync_ExistingRole_ReturnsNameCollisionWithoutCreatingRole()
    {
        await using TestFixture fixture = await TestFixture.CreateAsync();
        var existing = new IdentityRole("Auditor");
        fixture.RoleManager.Setup(m => m.FindByNameAsync("Auditor")).ReturnsAsync(existing);

        (RoleCreateOutcome status, RoleId? roleId, string? errorMessage) =
            await fixture.Store.CreateRoleAsync(new RoleCreateInputModel { Name = "Auditor" });

        Assert.Equal(RoleCreateOutcome.NameCollision, status);
        Assert.Null(roleId);
        Assert.Null(errorMessage);
        fixture.RoleManager.Verify(m => m.CreateAsync(It.IsAny<IdentityRole>()), Times.Never);
    }

    [Fact]
    public async Task CreateRoleAsync_ValidationFailure_RollsBackAndFormatsErrors()
    {
        await using TestFixture fixture = await TestFixture.CreateAsync();
        fixture.RoleManager.Setup(m => m.FindByNameAsync("BadRole")).ReturnsAsync((IdentityRole?)null);
        fixture.RoleManager.Setup(m => m.CreateAsync(It.IsAny<IdentityRole>()))
            .ReturnsAsync(IdentityResult.Failed(
                new IdentityError { Description = "Invalid role name." },
                new IdentityError { Description = "Must be alphanumeric." }));

        (RoleCreateOutcome status, RoleId? roleId, string? errorMessage) =
            await fixture.Store.CreateRoleAsync(new RoleCreateInputModel { Name = "BadRole" });

        Assert.Equal(RoleCreateOutcome.ValidationFailed, status);
        Assert.Null(roleId);
        Assert.Equal("Invalid role name. Must be alphanumeric.", errorMessage);
        Assert.Null(fixture.DbContext.Database.CurrentTransaction);
    }

    [Fact]
    public async Task DeleteRoleAsync_ProtectedRole_ReturnsProtectedRoleBlockedIgnoringCase()
    {
        await using TestFixture fixture = await TestFixture.CreateAsync();
        IdentityRole role = await fixture.SeedRoleAsync(ProtectedAdminRoles.SysAdmin);
        fixture.RoleManager.Setup(m => m.FindByIdAsync(role.Id)).ReturnsAsync(role);

        (RoleDeleteOutcome status, string targetName, IReadOnlyList<UserId> affectedUserIds) =
            await fixture.Store.DeleteRoleAsync(RoleId.Create(role.Id), "sysadmin");

        Assert.Equal(RoleDeleteOutcome.ProtectedRoleBlocked, status);
        Assert.Equal(ProtectedAdminRoles.SysAdmin, targetName);
        Assert.Empty(affectedUserIds);
        fixture.RoleManager.Verify(m => m.DeleteAsync(It.IsAny<IdentityRole>()), Times.Never);
        fixture.CacheInvalidator.Verify(i => i.InvalidateUserAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task DeleteRoleAsync_MoreThanOneBatchOfMembers_RotatesAllStampsAndInvalidatesCacheAfterCommit()
    {
        await using TestFixture fixture = await TestFixture.CreateAsync();
        IdentityRole role = await fixture.SeedRoleAsync("BulkRole");
        const int memberCount = 505;
        var initialStamps = new Dictionary<string, (string SecurityStamp, string ConcurrencyStamp)>(memberCount);

        var users = new List<ApplicationUser>(memberCount);
        var userRoles = new List<IdentityUserRole<string>>(memberCount);
        for (int i = 0; i < memberCount; i++)
        {
            string id = $"bulk-user-{i:D4}";
            string securityStamp = $"stamp-{i}";
            string concurrencyStamp = $"concurrency-{i}";
            initialStamps[id] = (securityStamp, concurrencyStamp);
            users.Add(new ApplicationUser
            {
                Id = id,
                UserName = id,
                NormalizedUserName = id.ToUpperInvariant(),
                SecurityStamp = securityStamp,
                ConcurrencyStamp = concurrencyStamp
            });
            userRoles.Add(new IdentityUserRole<string> { UserId = id, RoleId = role.Id });
        }

        fixture.DbContext.Users.AddRange(users);
        fixture.DbContext.UserRoles.AddRange(userRoles);
        await fixture.DbContext.SaveChangesAsync();
        fixture.DbContext.ChangeTracker.Clear();

        fixture.RoleManager.Setup(m => m.FindByIdAsync(role.Id)).ReturnsAsync(role);
        fixture.RoleManager.Setup(m => m.DeleteAsync(role)).ReturnsAsync(IdentityResult.Success);

        var evictedUserIds = new HashSet<string>();
        bool transactionActiveDuringInvalidation = false;
        fixture.CacheInvalidator
            .Setup(i => i.InvalidateUserAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .Callback<string, CancellationToken>((userId, _) =>
            {
                if (fixture.DbContext.Database.CurrentTransaction is not null)
                    transactionActiveDuringInvalidation = true;
                evictedUserIds.Add(userId);
            })
            .Returns(Task.CompletedTask);

        (RoleDeleteOutcome status, string targetName, IReadOnlyList<UserId> affectedUserIds) =
            await fixture.Store.DeleteRoleAsync(RoleId.Create(role.Id), ProtectedAdminRoles.SysAdmin);

        Assert.Equal(RoleDeleteOutcome.Succeeded, status);
        Assert.Equal("BulkRole", targetName);
        Assert.Equal(memberCount, affectedUserIds.Count);
        Assert.False(transactionActiveDuringInvalidation);
        Assert.Equal(memberCount, evictedUserIds.Count);

        List<ApplicationUser> updatedUsers = await fixture.DbContext.Users.AsNoTracking().ToListAsync();
        Assert.Equal(memberCount, updatedUsers.Count);
        foreach (ApplicationUser user in updatedUsers)
        {
            (string oldSecurity, string oldConcurrency) = initialStamps[user.Id];
            Assert.NotEqual(oldSecurity, user.SecurityStamp);
            Assert.NotEqual(oldConcurrency, user.ConcurrencyStamp);
        }
    }

    [Fact]
    public async Task DeleteRoleAsync_ExactBatchBoundaryMembers_TerminatesCleanlyWithoutDuplicateRotations()
    {
        var commandCounter = new SqlCommandCaptureInterceptor();
        await using TestFixture fixture = await TestFixture.CreateAsync(commandCounter);
        IdentityRole role = await fixture.SeedRoleAsync("ExactBatchRole");
        const int memberCount = 500;
        var initialStamps = new Dictionary<string, (string SecurityStamp, string ConcurrencyStamp)>(memberCount);

        var users = new List<ApplicationUser>(memberCount);
        var userRoles = new List<IdentityUserRole<string>>(memberCount);
        for (int i = 0; i < memberCount; i++)
        {
            string id = $"exact-user-{i:D4}";
            string securityStamp = $"stamp-{i}";
            string concurrencyStamp = $"concurrency-{i}";
            initialStamps[id] = (securityStamp, concurrencyStamp);
            users.Add(new ApplicationUser
            {
                Id = id,
                UserName = id,
                NormalizedUserName = id.ToUpperInvariant(),
                SecurityStamp = securityStamp,
                ConcurrencyStamp = concurrencyStamp
            });
            userRoles.Add(new IdentityUserRole<string> { UserId = id, RoleId = role.Id });
        }

        fixture.DbContext.Users.AddRange(users);
        fixture.DbContext.UserRoles.AddRange(userRoles);
        await fixture.DbContext.SaveChangesAsync();
        fixture.DbContext.ChangeTracker.Clear();

        fixture.RoleManager.Setup(m => m.FindByIdAsync(role.Id)).ReturnsAsync(role);
        fixture.RoleManager.Setup(m => m.DeleteAsync(role)).ReturnsAsync(IdentityResult.Success);

        var evictedUserIds = new List<string>(memberCount);
        fixture.CacheInvalidator
            .Setup(i => i.InvalidateUserAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .Callback<string, CancellationToken>((userId, _) => evictedUserIds.Add(userId))
            .Returns(Task.CompletedTask);

        commandCounter.Reset();

        (RoleDeleteOutcome status, string targetName, IReadOnlyList<UserId> affectedUserIds) =
            await fixture.Store.DeleteRoleAsync(RoleId.Create(role.Id), ProtectedAdminRoles.SysAdmin);

        Assert.Equal(RoleDeleteOutcome.Succeeded, status);
        Assert.Equal("ExactBatchRole", targetName);
        Assert.Equal(memberCount, affectedUserIds.Count);
        Assert.Equal(memberCount, affectedUserIds.Select(id => id.Value).Distinct(StringComparer.Ordinal).Count());
        Assert.Equal(memberCount, evictedUserIds.Count);
        Assert.Equal(memberCount, evictedUserIds.Distinct(StringComparer.Ordinal).Count());

        // 2 keyset SELECTs (500 rows, then 0 rows) and exactly 1 UPDATE (no empty-batch update).
        Assert.Equal(2, commandCounter.UserRoleSelectCount);
        Assert.Equal(1, commandCounter.UserUpdateCount);

        List<ApplicationUser> updatedUsers = await fixture.DbContext.Users.AsNoTracking().ToListAsync();
        Assert.Equal(memberCount, updatedUsers.Count);
        foreach (ApplicationUser user in updatedUsers)
        {
            (string oldSecurity, string oldConcurrency) = initialStamps[user.Id];
            Assert.NotEqual(oldSecurity, user.SecurityStamp);
            Assert.NotEqual(oldConcurrency, user.ConcurrencyStamp);
        }
    }

    [Fact]
    public async Task DeleteRoleAsync_ValidationFailure_RollsBackRotatedStampsAndSkipsCacheInvalidation()
    {
        await using TestFixture fixture = await TestFixture.CreateAsync();
        IdentityRole role = await fixture.SeedRoleAsync("FailDeleteRole");

        var user1 = new ApplicationUser
        {
            Id = "fail-u1",
            UserName = "fail-u1",
            NormalizedUserName = "FAIL-U1",
            SecurityStamp = "orig-stamp-1",
            ConcurrencyStamp = "orig-conc-1"
        };
        var user2 = new ApplicationUser
        {
            Id = "fail-u2",
            UserName = "fail-u2",
            NormalizedUserName = "FAIL-U2",
            SecurityStamp = "orig-stamp-2",
            ConcurrencyStamp = "orig-conc-2"
        };

        fixture.DbContext.Users.AddRange(user1, user2);
        fixture.DbContext.UserRoles.AddRange(
            new IdentityUserRole<string> { UserId = user1.Id, RoleId = role.Id },
            new IdentityUserRole<string> { UserId = user2.Id, RoleId = role.Id });
        await fixture.DbContext.SaveChangesAsync();
        fixture.DbContext.ChangeTracker.Clear();

        fixture.RoleManager.Setup(m => m.FindByIdAsync(role.Id)).ReturnsAsync(role);
        fixture.RoleManager.Setup(m => m.DeleteAsync(role))
            .ReturnsAsync(IdentityResult.Failed(new IdentityError { Description = "Delete failed." }));

        (RoleDeleteOutcome status, string targetName, IReadOnlyList<UserId> affectedUserIds) =
            await fixture.Store.DeleteRoleAsync(RoleId.Create(role.Id), ProtectedAdminRoles.SysAdmin);

        Assert.Equal(RoleDeleteOutcome.ValidationFailed, status);
        Assert.Equal("FailDeleteRole", targetName);
        Assert.Empty(affectedUserIds);
        Assert.Null(fixture.DbContext.Database.CurrentTransaction);
        fixture.CacheInvalidator.Verify(
            i => i.InvalidateUserAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()),
            Times.Never);

        List<ApplicationUser> persistedUsers = await fixture.DbContext.Users.AsNoTracking().OrderBy(u => u.Id).ToListAsync();
        Assert.Equal("orig-stamp-1", persistedUsers[0].SecurityStamp);
        Assert.Equal("orig-conc-1", persistedUsers[0].ConcurrencyStamp);
        Assert.Equal("orig-stamp-2", persistedUsers[1].SecurityStamp);
        Assert.Equal("orig-conc-2", persistedUsers[1].ConcurrencyStamp);
    }

    private sealed class SqlCommandCaptureInterceptor : DbCommandInterceptor
    {
        public int UserRoleSelectCount { get; private set; }
        public int UserUpdateCount { get; private set; }

        public void Reset()
        {
            UserRoleSelectCount = 0;
            UserUpdateCount = 0;
        }

        public override ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(
            DbCommand command,
            CommandEventData eventData,
            InterceptionResult<DbDataReader> result,
            CancellationToken cancellationToken = default)
        {
            if (command.CommandText.TrimStart().StartsWith("SELECT", StringComparison.OrdinalIgnoreCase) &&
                command.CommandText.Contains("AspNetUserRoles", StringComparison.OrdinalIgnoreCase))
                UserRoleSelectCount++;

            return ValueTask.FromResult(result);
        }

        public override ValueTask<InterceptionResult<int>> NonQueryExecutingAsync(
            DbCommand command,
            CommandEventData eventData,
            InterceptionResult<int> result,
            CancellationToken cancellationToken = default)
        {
            if (command.CommandText.TrimStart().StartsWith("UPDATE", StringComparison.OrdinalIgnoreCase) &&
                command.CommandText.Contains("AspNetUsers", StringComparison.OrdinalIgnoreCase))
                UserUpdateCount++;

            return ValueTask.FromResult(result);
        }
    }

    private sealed class TestFixture : IAsyncDisposable
    {
        private readonly SqliteConnection _connection;

        private TestFixture(SqliteConnection connection, ApplicationDbContext dbContext)
        {
            _connection = connection;
            DbContext = dbContext;
            RoleManager = new Mock<RoleManager<IdentityRole>>(
                Mock.Of<IRoleStore<IdentityRole>>(),
                null!, null!, null!, null!);
            CacheInvalidator = new Mock<ISecurityStampCacheInvalidator>();
            Store = new EfRoleAdministrationStore(DbContext, RoleManager.Object, CacheInvalidator.Object);
        }

        public ApplicationDbContext DbContext { get; }
        public Mock<RoleManager<IdentityRole>> RoleManager { get; }
        public Mock<ISecurityStampCacheInvalidator> CacheInvalidator { get; }
        public EfRoleAdministrationStore Store { get; }

        public static async Task<TestFixture> CreateAsync(params IInterceptor[] interceptors)
        {
            var connection = new SqliteConnection("DataSource=:memory:");
            await connection.OpenAsync();

            DbContextOptionsBuilder<ApplicationDbContext> builder = new DbContextOptionsBuilder<ApplicationDbContext>()
                .UseSqlite(connection);

            if (interceptors.Length > 0)
                builder.AddInterceptors(interceptors);

            var dbContext = new ApplicationDbContext(builder.Options);
            await dbContext.Database.EnsureCreatedAsync();

            return new TestFixture(connection, dbContext);
        }

        public async Task<IdentityRole> SeedRoleAsync(string name)
        {
            var role = new IdentityRole
            {
                Id = $"role-{name.ToLowerInvariant()}",
                Name = name,
                NormalizedName = name.ToUpperInvariant()
            };
            DbContext.Roles.Add(role);
            await DbContext.SaveChangesAsync();
            DbContext.ChangeTracker.Clear();
            return role;
        }

        public async ValueTask DisposeAsync()
        {
            await DbContext.DisposeAsync();
            await _connection.DisposeAsync();
        }
    }
}
