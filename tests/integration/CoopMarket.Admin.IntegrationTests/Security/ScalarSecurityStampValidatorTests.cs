using System.Data.Common;
using System.Security.Claims;
using CoopMarket.Configuration;
using CoopMarket.Data;
using CoopMarket.Security;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Identity;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.Time.Testing;
using Moq;

namespace CoopMarket.Admin.IntegrationTests.Security;

public sealed class ScalarSecurityStampValidatorTests : IDisposable
{
    private readonly SqliteConnection _connection;
    private readonly RecordingReadInterceptor _interceptor = new();
    private readonly ApplicationDbContext _dbContext;
    private readonly Mock<SignInManager<ApplicationUser>> _signInManager;
    private readonly IdentityOptions _identityOptions = new();
    private readonly FakeTimeProvider _timeProvider = new(new DateTimeOffset(2026, 1, 1, 12, 0, 0, TimeSpan.Zero));
    private readonly MemoryCache _memoryCache = new(new MemoryCacheOptions());
    private readonly MemorySecurityStampCache _securityStampCache;

    public ScalarSecurityStampValidatorTests()
    {
        _connection = new SqliteConnection("DataSource=:memory:");
        _connection.Open();

        DbContextOptions<ApplicationDbContext> options = new DbContextOptionsBuilder<ApplicationDbContext>()
            .UseSqlite(_connection)
            .AddInterceptors(_interceptor)
            .Options;

        _dbContext = new ApplicationDbContext(options);
        _dbContext.Database.EnsureCreated();

        var userStore = new Mock<IUserStore<ApplicationUser>>();
        var userManager = new Mock<UserManager<ApplicationUser>>(
            userStore.Object, null!, null!, null!, null!, null!, null!, null!, null!);
        var contextAccessor = new Mock<IHttpContextAccessor>();
        var claimsFactory = new Mock<IUserClaimsPrincipalFactory<ApplicationUser>>();
        var identityOptions = Options.Create(_identityOptions);
        var logger = new Mock<ILogger<SignInManager<ApplicationUser>>>();
        var schemes = new Mock<IAuthenticationSchemeProvider>();
        var confirmation = new Mock<IUserConfirmation<ApplicationUser>>();

        _signInManager = new Mock<SignInManager<ApplicationUser>>(
            userManager.Object,
            contextAccessor.Object,
            claimsFactory.Object,
            identityOptions,
            logger.Object,
            schemes.Object,
            confirmation.Object);
        _signInManager.Setup(m => m.SignOutAsync()).Returns(Task.CompletedTask);
        _securityStampCache = new MemorySecurityStampCache(
            _memoryCache,
            Options.Create(new IdentityServerCachingOptions()),
            _timeProvider);
    }

    public void Dispose()
    {
        _memoryCache.Dispose();
        _dbContext.Dispose();
        _connection.Dispose();
    }

    [Fact]
    public async Task Should_LeavePrincipalUnchangedWithoutRenewalAndRunSingleScalarQuery_When_ValidateWithMatchingStamp()
    {
        await SeedUserAsync("user-1", "stamp-abc");
        _interceptor.Reset();

        ClaimsPrincipal principal = CreatePrincipal("user-1", "stamp-abc");
        CookieValidatePrincipalContext context = CreateContext(principal, _timeProvider.GetUtcNow());
        ScalarSecurityStampValidator validator = CreateValidator(TimeSpan.Zero);

        await validator.ValidateAsync(context);

        Assert.Same(principal, context.Principal);
        Assert.False(context.ShouldRenew);
        _signInManager.Verify(m => m.SignOutAsync(), Times.Never);

        Assert.Single(_interceptor.Commands);
        string sql = _interceptor.Commands[0];
        Assert.Contains("SecurityStamp", sql, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("PasswordHash", sql, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("AspNetUserRoles", sql, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("AspNetUserClaims", sql, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task Should_RejectPrincipalAndSignOut_When_ValidateWithMismatchedStamp()
    {
        await SeedUserAsync("user-1", "stamp-new");
        _interceptor.Reset();

        ClaimsPrincipal principal = CreatePrincipal("user-1", "stamp-old");
        CookieValidatePrincipalContext context = CreateContext(principal);
        ScalarSecurityStampValidator validator = CreateValidator(TimeSpan.Zero);

        await validator.ValidateAsync(context);

        Assert.Null(context.Principal);
        Assert.False(context.ShouldRenew);
        _signInManager.Verify(m => m.SignOutAsync(), Times.Once);
        Assert.Single(_interceptor.Commands);
    }

    [Fact]
    public async Task Should_RejectPrincipalAndSignOut_When_ValidateWithDeletedUser()
    {
        _interceptor.Reset();

        ClaimsPrincipal principal = CreatePrincipal("missing-user", "stamp-abc");
        CookieValidatePrincipalContext context = CreateContext(principal);
        ScalarSecurityStampValidator validator = CreateValidator(TimeSpan.Zero);

        await validator.ValidateAsync(context);

        Assert.Null(context.Principal);
        _signInManager.Verify(m => m.SignOutAsync(), Times.Once);
        Assert.Single(_interceptor.Commands);
    }

    [Fact]
    public async Task Should_RejectPrincipalAndSignOut_When_ValidateWithNullStoredStamp()
    {
        await SeedUserAsync("user-null-stamp", null);
        _interceptor.Reset();

        ClaimsPrincipal principal = CreatePrincipal("user-null-stamp", "stamp-abc");
        CookieValidatePrincipalContext context = CreateContext(principal);
        ScalarSecurityStampValidator validator = CreateValidator(TimeSpan.Zero);

        await validator.ValidateAsync(context);

        Assert.Null(context.Principal);
        _signInManager.Verify(m => m.SignOutAsync(), Times.Once);
        Assert.Single(_interceptor.Commands);
    }

    [Fact]
    public async Task Should_FailClosedWithoutQueryingDatabase_When_ValidateWithMissingUserIdClaim()
    {
        _interceptor.Reset();

        var principal = new ClaimsPrincipal(new ClaimsIdentity(
        [
            new Claim(_identityOptions.ClaimsIdentity.SecurityStampClaimType, "stamp-abc")
        ], IdentityConstants.ApplicationScheme));
        CookieValidatePrincipalContext context = CreateContext(principal);
        ScalarSecurityStampValidator validator = CreateValidator(TimeSpan.Zero);

        await validator.ValidateAsync(context);

        Assert.Null(context.Principal);
        _signInManager.Verify(m => m.SignOutAsync(), Times.Once);
        Assert.Empty(_interceptor.Commands);
    }

    [Fact]
    public async Task Should_FailClosedWithoutQueryingDatabase_When_ValidateWithMissingSecurityStampClaim()
    {
        _interceptor.Reset();

        var principal = new ClaimsPrincipal(new ClaimsIdentity(
        [
            new Claim(_identityOptions.ClaimsIdentity.UserIdClaimType, "user-1")
        ], IdentityConstants.ApplicationScheme));
        CookieValidatePrincipalContext context = CreateContext(principal);
        ScalarSecurityStampValidator validator = CreateValidator(TimeSpan.Zero);

        await validator.ValidateAsync(context);

        Assert.Null(context.Principal);
        _signInManager.Verify(m => m.SignOutAsync(), Times.Once);
        Assert.Empty(_interceptor.Commands);
    }

    [Fact]
    public async Task Should_SkipWithinIntervalAndValidateAfterInterval_When_ValidateWithNonZeroValidationInterval()
    {
        await SeedUserAsync("user-1", "stamp-new");
        _interceptor.Reset();

        DateTimeOffset issuedUtc = _timeProvider.GetUtcNow();
        ScalarSecurityStampValidator validator = CreateValidator(TimeSpan.FromMinutes(5));

        // Within interval: skips DB query and leaves principal untouched.
        _timeProvider.Advance(TimeSpan.FromMinutes(4));
        ClaimsPrincipal withinPrincipal = CreatePrincipal("user-1", "stamp-old");
        CookieValidatePrincipalContext withinContext = CreateContext(withinPrincipal, issuedUtc);
        await validator.ValidateAsync(withinContext);

        Assert.Same(withinPrincipal, withinContext.Principal);
        Assert.Empty(_interceptor.Commands);
        _signInManager.Verify(m => m.SignOutAsync(), Times.Never);

        // Past interval: runs scalar query and rejects mismatched stamp.
        _timeProvider.Advance(TimeSpan.FromMinutes(2));
        ClaimsPrincipal afterPrincipal = CreatePrincipal("user-1", "stamp-old");
        CookieValidatePrincipalContext afterContext = CreateContext(afterPrincipal, issuedUtc);
        await validator.ValidateAsync(afterContext);

        Assert.Null(afterContext.Principal);
        Assert.Single(_interceptor.Commands);
        _signInManager.Verify(m => m.SignOutAsync(), Times.Once);
    }

    [Fact]
    public async Task Should_HitDatabaseOnlyOnce_When_ValidateWithRepeatedRequestsWithinTtl()
    {
        await SeedUserAsync("user-cached", "stamp-abc");
        _interceptor.Reset();

        ScalarSecurityStampValidator validator = CreateValidator(TimeSpan.Zero);

        for (int i = 0; i < 5; i++)
        {
            ClaimsPrincipal principal = CreatePrincipal("user-cached", "stamp-abc");
            CookieValidatePrincipalContext context = CreateContext(principal, _timeProvider.GetUtcNow());

            await validator.ValidateAsync(context);

            Assert.Same(principal, context.Principal);
            Assert.False(context.ShouldRenew);
        }

        _signInManager.Verify(m => m.SignOutAsync(), Times.Never);
        Assert.Single(_interceptor.Commands);
    }

    [Fact]
    public async Task Should_QueryDatabaseAgainAndDetectOutOfBandRotation_When_ValidateAfterTtlExpiry()
    {
        await SeedUserAsync("user-ttl", "stamp-v1");
        _interceptor.Reset();

        ScalarSecurityStampValidator validator = CreateValidator(TimeSpan.Zero);

        // First request warms cache.
        ClaimsPrincipal initialPrincipal = CreatePrincipal("user-ttl", "stamp-v1");
        CookieValidatePrincipalContext initialContext = CreateContext(initialPrincipal);
        await validator.ValidateAsync(initialContext);
        Assert.Same(initialPrincipal, initialContext.Principal);
        Assert.Single(_interceptor.Commands);

        // Rotate stamp directly in DB (simulating an out-of-band update).
        await UpdateStoredStampAsync("user-ttl", "stamp-v2");

        // Still within 60-second TTL: served from cache without hitting DB.
        _timeProvider.Advance(TimeSpan.FromSeconds(59));
        ClaimsPrincipal withinTtlPrincipal = CreatePrincipal("user-ttl", "stamp-v1");
        CookieValidatePrincipalContext withinTtlContext = CreateContext(withinTtlPrincipal);
        await validator.ValidateAsync(withinTtlContext);
        Assert.Same(withinTtlPrincipal, withinTtlContext.Principal);
        Assert.Single(_interceptor.Commands);

        // Advance past 60-second TTL: re-queries DB and rejects stale cookie.
        _timeProvider.Advance(TimeSpan.FromSeconds(2));
        ClaimsPrincipal afterTtlPrincipal = CreatePrincipal("user-ttl", "stamp-v1");
        CookieValidatePrincipalContext afterTtlContext = CreateContext(afterTtlPrincipal);
        await validator.ValidateAsync(afterTtlContext);

        Assert.Null(afterTtlContext.Principal);
        Assert.Equal(2, _interceptor.Commands.Count);
        _signInManager.Verify(m => m.SignOutAsync(), Times.Once);
    }

    [Fact]
    public async Task Should_ImmediatelyQueryDatabaseWithinTtl_When_ValidateAfterCacheInvalidation()
    {
        await SeedUserAsync("user-evict", "stamp-v1");
        _interceptor.Reset();

        ScalarSecurityStampValidator validator = CreateValidator(TimeSpan.Zero);

        // First request warms cache.
        ClaimsPrincipal initialPrincipal = CreatePrincipal("user-evict", "stamp-v1");
        CookieValidatePrincipalContext initialContext = CreateContext(initialPrincipal);
        await validator.ValidateAsync(initialContext);
        Assert.Same(initialPrincipal, initialContext.Principal);
        Assert.Single(_interceptor.Commands);

        // Rotate stamp in DB and immediately evict cache entry.
        await UpdateStoredStampAsync("user-evict", "stamp-v2");
        await _securityStampCache.InvalidateUserAsync("user-evict");

        // Next request within TTL misses cache, re-queries DB, and rejects stale cookie.
        ClaimsPrincipal revokedPrincipal = CreatePrincipal("user-evict", "stamp-v1");
        CookieValidatePrincipalContext revokedContext = CreateContext(revokedPrincipal);
        await validator.ValidateAsync(revokedContext);

        Assert.Null(revokedContext.Principal);
        Assert.Equal(2, _interceptor.Commands.Count);
        _signInManager.Verify(m => m.SignOutAsync(), Times.Once);
    }

    [Fact]
    public async Task Should_NotBeCachedAsValid_When_ValidateWithDeletedOrMissingUser()
    {
        _interceptor.Reset();

        ScalarSecurityStampValidator validator = CreateValidator(TimeSpan.Zero);

        ClaimsPrincipal firstPrincipal = CreatePrincipal("deleted-user", "stamp-abc");
        CookieValidatePrincipalContext firstContext = CreateContext(firstPrincipal);
        await validator.ValidateAsync(firstContext);
        Assert.Null(firstContext.Principal);

        ClaimsPrincipal secondPrincipal = CreatePrincipal("deleted-user", "stamp-abc");
        CookieValidatePrincipalContext secondContext = CreateContext(secondPrincipal);
        await validator.ValidateAsync(secondContext);
        Assert.Null(secondContext.Principal);

        // Missing users are not cached; both requests fail closed and hit DB.
        Assert.Equal(2, _interceptor.Commands.Count);
        _signInManager.Verify(m => m.SignOutAsync(), Times.Exactly(2));
    }

    [Fact]
    public async Task Should_FailClosedWithoutTouchingCacheOrDatabase_When_ValidateWithMissingClaims()
    {
        var cacheMock = new Mock<ISecurityStampCache>(MockBehavior.Strict);
        var validator = new ScalarSecurityStampValidator(
            _dbContext,
            _signInManager.Object,
            Options.Create(_identityOptions),
            Options.Create(new SecurityStampValidatorOptions { ValidationInterval = TimeSpan.Zero }),
            cacheMock.Object,
            _timeProvider);

        var missingUserIdPrincipal = new ClaimsPrincipal(new ClaimsIdentity(
        [
            new Claim(_identityOptions.ClaimsIdentity.SecurityStampClaimType, "stamp-abc")
        ], IdentityConstants.ApplicationScheme));
        CookieValidatePrincipalContext missingUserIdContext = CreateContext(missingUserIdPrincipal);
        await validator.ValidateAsync(missingUserIdContext);
        Assert.Null(missingUserIdContext.Principal);

        var missingStampPrincipal = new ClaimsPrincipal(new ClaimsIdentity(
        [
            new Claim(_identityOptions.ClaimsIdentity.UserIdClaimType, "user-1")
        ], IdentityConstants.ApplicationScheme));
        CookieValidatePrincipalContext missingStampContext = CreateContext(missingStampPrincipal);
        await validator.ValidateAsync(missingStampContext);
        Assert.Null(missingStampContext.Principal);

        Assert.Empty(_interceptor.Commands);
        cacheMock.VerifyNoOtherCalls();
        _signInManager.Verify(m => m.SignOutAsync(), Times.Exactly(2));
    }

    [Fact]
    public async Task Should_CoalesceConcurrentMissesIntoSingleFetch_When_ParallelGetOrFetchAsyncCallsForSameUser()
    {
        const int concurrency = 16;
        int fetchCount = 0;
        var leaderStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var releaseFetch = new TaskCompletionSource<string?>(TaskCreationOptions.RunContinuationsAsynchronously);

        Task<string?> FetchAsync(CancellationToken _)
        {
            Interlocked.Increment(ref fetchCount);
            leaderStarted.TrySetResult();
            return releaseFetch.Task;
        }

        Task<string?> leaderTask = _securityStampCache.GetOrFetchAsync("user-burst", FetchAsync).AsTask();
        await leaderStarted.Task.WaitAsync(TimeSpan.FromSeconds(5));

        var tasks = new Task<string?>[concurrency];
        tasks[0] = leaderTask;
        for (int i = 1; i < concurrency; i++)
            tasks[i] = _securityStampCache.GetOrFetchAsync("user-burst", FetchAsync).AsTask();

        releaseFetch.SetResult("stamp-burst");

        string?[] results = await Task.WhenAll(tasks).WaitAsync(TimeSpan.FromSeconds(5));

        Assert.Equal(1, Volatile.Read(ref fetchCount));
        Assert.All(results, stamp => Assert.Equal("stamp-burst", stamp));

        // Subsequent request hits the populated cache with zero extra fetches.
        string? cached = await _securityStampCache.GetOrFetchAsync("user-burst", FetchAsync);
        Assert.Equal("stamp-burst", cached);
        Assert.Equal(1, Volatile.Read(ref fetchCount));
    }

    [Fact]
    public async Task Should_NotBlockDifferentUsers_When_ConcurrentCacheMissesOccur()
    {
        var userAStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var releaseUserA = new TaskCompletionSource<string?>(TaskCreationOptions.RunContinuationsAsynchronously);

        Task<string?> userATask = _securityStampCache.GetOrFetchAsync(
            "user-a",
            _ =>
            {
                userAStarted.TrySetResult();
                return releaseUserA.Task;
            }).AsTask();

        await userAStarted.Task.WaitAsync(TimeSpan.FromSeconds(5));

        string? userBStamp = await _securityStampCache.GetOrFetchAsync(
            "user-b",
            _ => Task.FromResult<string?>("stamp-b"))
            .AsTask()
            .WaitAsync(TimeSpan.FromSeconds(5));

        Assert.Equal("stamp-b", userBStamp);
        Assert.False(userATask.IsCompleted);

        releaseUserA.SetResult("stamp-a");
        Assert.Equal("stamp-a", await userATask.WaitAsync(TimeSpan.FromSeconds(5)));
    }

    [Fact]
    public async Task Should_PreventStaleRepopulationAndQueryAgain_When_InvalidateUserAsyncRunsDuringInFlightFetch()
    {
        await SeedUserAsync("user-race", "stamp-old");
        _interceptor.Reset();

        var fetchStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var releaseFetch = new TaskCompletionSource<string?>(TaskCreationOptions.RunContinuationsAsynchronously);

        Task<string?> inFlightTask = _securityStampCache.GetOrFetchAsync(
            "user-race",
            _ =>
            {
                fetchStarted.TrySetResult();
                return releaseFetch.Task;
            }).AsTask();

        await fetchStarted.Task.WaitAsync(TimeSpan.FromSeconds(5));

        // Rotate stamp in DB and invalidate while the pre-rotation fetch is still in flight.
        await UpdateStoredStampAsync("user-race", "stamp-new");
        await _securityStampCache.InvalidateUserAsync("user-race");

        // Pre-rotation fetch now completes with the stale stamp; it must not repopulate IMemoryCache.
        releaseFetch.SetResult("stamp-old");
        Assert.Equal("stamp-old", await inFlightTask.WaitAsync(TimeSpan.FromSeconds(5)));

        // Next validation request must miss the cache, query the DB for stamp-new, and reject the stale cookie.
        ScalarSecurityStampValidator validator = CreateValidator(TimeSpan.Zero);
        ClaimsPrincipal stalePrincipal = CreatePrincipal("user-race", "stamp-old");
        CookieValidatePrincipalContext context = CreateContext(stalePrincipal);

        await validator.ValidateAsync(context);

        Assert.Null(context.Principal);
        Assert.Single(_interceptor.Commands);
        _signInManager.Verify(m => m.SignOutAsync(), Times.Once);
    }

    [Fact]
    public async Task Should_NotClobberPostInvalidationCachedStamp_When_PreInvalidationFetchCompletesAfterward()
    {
        var firstFetchStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var releaseFirstFetch = new TaskCompletionSource<string?>(TaskCreationOptions.RunContinuationsAsynchronously);

        Task<string?> preInvalidationTask = _securityStampCache.GetOrFetchAsync(
            "user-overlap",
            _ =>
            {
                firstFetchStarted.TrySetResult();
                return releaseFirstFetch.Task;
            }).AsTask();

        await firstFetchStarted.Task.WaitAsync(TimeSpan.FromSeconds(5));

        await _securityStampCache.InvalidateUserAsync("user-overlap");

        // Post-invalidation caller must start a fresh fetch instead of coalescing onto the invalidated one.
        int postInvalidationFetches = 0;
        string? postInvalidationStamp = await _securityStampCache.GetOrFetchAsync(
            "user-overlap",
            _ =>
            {
                Interlocked.Increment(ref postInvalidationFetches);
                return Task.FromResult<string?>("stamp-v2");
            }).AsTask().WaitAsync(TimeSpan.FromSeconds(5));

        Assert.Equal("stamp-v2", postInvalidationStamp);
        Assert.Equal(1, postInvalidationFetches);

        // Even if the stale pre-invalidation fetch finishes afterward with null, it must not evict stamp-v2.
        releaseFirstFetch.SetResult(null);
        Assert.Null(await preInvalidationTask.WaitAsync(TimeSpan.FromSeconds(5)));

        string? cachedStamp = await _securityStampCache.GetOrFetchAsync(
            "user-overlap",
            _ =>
            {
                Interlocked.Increment(ref postInvalidationFetches);
                return Task.FromResult<string?>("unexpected-refetch");
            });

        Assert.Equal("stamp-v2", cachedStamp);
        Assert.Equal(1, postInvalidationFetches);
    }

    [Fact]
    public async Task Should_IsolateWaiterCancellationWithoutCancellingSharedFetch_When_WaiterCancels()
    {
        int fetchCount = 0;
        bool leaderTokenCancelled = false;
        var leaderStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var releaseLeader = new TaskCompletionSource<string?>(TaskCreationOptions.RunContinuationsAsynchronously);

        Task<string?> leaderTask = _securityStampCache.GetOrFetchAsync(
            "user-waiter-cancel",
            async ct =>
            {
                Interlocked.Increment(ref fetchCount);
                using CancellationTokenRegistration _ = ct.Register(() => leaderTokenCancelled = true);
                leaderStarted.TrySetResult();
                return await releaseLeader.Task;
            }).AsTask();

        await leaderStarted.Task.WaitAsync(TimeSpan.FromSeconds(5));

        using var waiterCts = new CancellationTokenSource();
        Task<string?> cancelledWaiterTask = _securityStampCache.GetOrFetchAsync(
            "user-waiter-cancel",
            _ =>
            {
                Interlocked.Increment(ref fetchCount);
                return Task.FromResult<string?>("unexpected");
            },
            waiterCts.Token).AsTask();

        Task<string?> activeWaiterTask = _securityStampCache.GetOrFetchAsync(
            "user-waiter-cancel",
            _ =>
            {
                Interlocked.Increment(ref fetchCount);
                return Task.FromResult<string?>("unexpected");
            }).AsTask();

        await waiterCts.CancelAsync();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => cancelledWaiterTask.WaitAsync(TimeSpan.FromSeconds(5)));
        Assert.False(leaderTokenCancelled);

        releaseLeader.SetResult("stamp-shared");

        Assert.Equal("stamp-shared", await leaderTask.WaitAsync(TimeSpan.FromSeconds(5)));
        Assert.Equal("stamp-shared", await activeWaiterTask.WaitAsync(TimeSpan.FromSeconds(5)));
        Assert.Equal(1, Volatile.Read(ref fetchCount));
    }

    [Fact]
    public async Task Should_RecoverWaitingCallersWithOwnDelegate_When_LeaderCancels()
    {
        var leaderStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var leaderCts = new CancellationTokenSource();

        Task<string?> leaderTask = _securityStampCache.GetOrFetchAsync(
            "user-leader-cancel",
            async ct =>
            {
                leaderStarted.TrySetResult();
                await Task.Delay(Timeout.Infinite, ct);
                return "never-reached";
            },
            leaderCts.Token).AsTask();

        await leaderStarted.Task.WaitAsync(TimeSpan.FromSeconds(5));

        int recoveryFetchCount = 0;
        var recoveryStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var releaseRecovery = new TaskCompletionSource<string?>(TaskCreationOptions.RunContinuationsAsynchronously);

        Task<string?> RecoveryFetchAsync(CancellationToken _)
        {
            Interlocked.Increment(ref recoveryFetchCount);
            recoveryStarted.TrySetResult();
            return releaseRecovery.Task;
        }

        Task<string?> waiter1Task = _securityStampCache.GetOrFetchAsync("user-leader-cancel", RecoveryFetchAsync).AsTask();
        Task<string?> waiter2Task = _securityStampCache.GetOrFetchAsync("user-leader-cancel", RecoveryFetchAsync).AsTask();

        await leaderCts.CancelAsync();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => leaderTask.WaitAsync(TimeSpan.FromSeconds(5)));

        await recoveryStarted.Task.WaitAsync(TimeSpan.FromSeconds(5));
        releaseRecovery.SetResult("stamp-recovered");

        string?[] recovered = await Task.WhenAll(waiter1Task, waiter2Task).WaitAsync(TimeSpan.FromSeconds(5));

        Assert.All(recovered, stamp => Assert.Equal("stamp-recovered", stamp));
        Assert.InRange(Volatile.Read(ref recoveryFetchCount), 1, 2);

        // Recovered stamp is cached for subsequent callers.
        string? cached = await _securityStampCache.GetOrFetchAsync(
            "user-leader-cancel",
            _ =>
            {
                Interlocked.Increment(ref recoveryFetchCount);
                return Task.FromResult<string?>("unexpected");
            });
        Assert.Equal("stamp-recovered", cached);
    }

    [Fact]
    public async Task Should_RecoverWaitingCallers_When_LeaderThrowsOperationCanceledWithoutToken()
    {
        var leaderStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var releaseLeader = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var leaderCts = new CancellationTokenSource();

        Task<string?> leaderTask = _securityStampCache.GetOrFetchAsync(
            "user-leader-cancel-no-token",
            async _ =>
            {
                leaderStarted.TrySetResult();
                await releaseLeader.Task;
                throw new OperationCanceledException();
            },
            leaderCts.Token).AsTask();

        await leaderStarted.Task.WaitAsync(TimeSpan.FromSeconds(5));

        int recoveryFetchCount = 0;
        Task<string?> waiterTask = _securityStampCache.GetOrFetchAsync(
            "user-leader-cancel-no-token",
            _ =>
            {
                Interlocked.Increment(ref recoveryFetchCount);
                return Task.FromResult<string?>("stamp-recovered-fallback");
            }).AsTask();

        await leaderCts.CancelAsync();
        releaseLeader.SetResult();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => leaderTask.WaitAsync(TimeSpan.FromSeconds(5)));

        string? recovered = await waiterTask.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal("stamp-recovered-fallback", recovered);
        Assert.Equal(1, Volatile.Read(ref recoveryFetchCount));

        // Recovered stamp is cached for subsequent callers.
        string? cached = await _securityStampCache.GetOrFetchAsync(
            "user-leader-cancel-no-token",
            _ =>
            {
                Interlocked.Increment(ref recoveryFetchCount);
                return Task.FromResult<string?>("unexpected");
            });
        Assert.Equal("stamp-recovered-fallback", cached);
        Assert.Equal(1, Volatile.Read(ref recoveryFetchCount));
    }

    [Fact]
    public async Task Should_RemoveInFlightEntryAndNotCacheException_When_LeaderFetchFaults()
    {
        int fetchCount = 0;
        var leaderStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var releaseLeader = new TaskCompletionSource<string?>(TaskCreationOptions.RunContinuationsAsynchronously);

        Task<string?> leaderTask = _securityStampCache.GetOrFetchAsync(
            "user-fault",
            async _ =>
            {
                Interlocked.Increment(ref fetchCount);
                leaderStarted.TrySetResult();
                return await releaseLeader.Task;
            }).AsTask();

        await leaderStarted.Task.WaitAsync(TimeSpan.FromSeconds(5));

        Task<string?> waiterTask = _securityStampCache.GetOrFetchAsync(
            "user-fault",
            _ =>
            {
                Interlocked.Increment(ref fetchCount);
                return Task.FromResult<string?>("unexpected");
            }).AsTask();

        releaseLeader.SetException(new InvalidOperationException("transient database failure"));

        await Assert.ThrowsAsync<InvalidOperationException>(() => leaderTask.WaitAsync(TimeSpan.FromSeconds(5)));
        await Assert.ThrowsAsync<InvalidOperationException>(() => waiterTask.WaitAsync(TimeSpan.FromSeconds(5)));
        Assert.Equal(1, Volatile.Read(ref fetchCount));

        // Subsequent caller must start a fresh fetch and succeed instead of observing a cached exception.
        string? healthyStamp = await _securityStampCache.GetOrFetchAsync(
            "user-fault",
            _ =>
            {
                Interlocked.Increment(ref fetchCount);
                return Task.FromResult<string?>("stamp-healthy");
            });

        Assert.Equal("stamp-healthy", healthyStamp);
        Assert.Equal(2, Volatile.Read(ref fetchCount));
    }

    [Fact]
    public async Task Should_CoalesceConcurrentNullStampsWithoutCaching_When_MissingUser()
    {
        const int concurrency = 8;
        int fetchCount = 0;
        var leaderStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var releaseFetch = new TaskCompletionSource<string?>(TaskCreationOptions.RunContinuationsAsynchronously);

        Task<string?> FetchNullAsync(CancellationToken _)
        {
            Interlocked.Increment(ref fetchCount);
            leaderStarted.TrySetResult();
            return releaseFetch.Task;
        }

        Task<string?> leaderTask = _securityStampCache.GetOrFetchAsync("missing-concurrent", FetchNullAsync).AsTask();
        await leaderStarted.Task.WaitAsync(TimeSpan.FromSeconds(5));

        var tasks = new Task<string?>[concurrency];
        tasks[0] = leaderTask;
        for (int i = 1; i < concurrency; i++)
            tasks[i] = _securityStampCache.GetOrFetchAsync("missing-concurrent", FetchNullAsync).AsTask();

        releaseFetch.SetResult(null);

        string?[] results = await Task.WhenAll(tasks).WaitAsync(TimeSpan.FromSeconds(5));

        Assert.Equal(1, Volatile.Read(ref fetchCount));
        Assert.All(results, Assert.Null);

        // Null stamps remain uncached; next request fetches again.
        string? second = await _securityStampCache.GetOrFetchAsync(
            "missing-concurrent",
            _ =>
            {
                Interlocked.Increment(ref fetchCount);
                return Task.FromResult<string?>(null);
            });

        Assert.Null(second);
        Assert.Equal(2, Volatile.Read(ref fetchCount));
    }

    private ScalarSecurityStampValidator CreateValidator(TimeSpan validationInterval) => new(
        _dbContext,
        _signInManager.Object,
        Options.Create(_identityOptions),
        Options.Create(new SecurityStampValidatorOptions { ValidationInterval = validationInterval }),
        _securityStampCache,
        _timeProvider);

    private ClaimsPrincipal CreatePrincipal(string userId, string securityStamp) => new(
        new ClaimsIdentity(
        [
            new Claim(_identityOptions.ClaimsIdentity.UserIdClaimType, userId),
            new Claim(_identityOptions.ClaimsIdentity.SecurityStampClaimType, securityStamp)
        ], IdentityConstants.ApplicationScheme));

    private static CookieValidatePrincipalContext CreateContext(
        ClaimsPrincipal principal,
        DateTimeOffset? issuedUtc = null)
    {
        var properties = new AuthenticationProperties { IssuedUtc = issuedUtc };
        var ticket = new AuthenticationTicket(principal, properties, IdentityConstants.ApplicationScheme);
        var scheme = new AuthenticationScheme(
            IdentityConstants.ApplicationScheme,
            IdentityConstants.ApplicationScheme,
            typeof(CookieAuthenticationHandler));

        return new CookieValidatePrincipalContext(
            new DefaultHttpContext(),
            scheme,
            new CookieAuthenticationOptions(),
            ticket);
    }

    private async Task SeedUserAsync(string id, string? securityStamp)
    {
        _dbContext.Users.Add(new ApplicationUser
        {
            Id = id,
            UserName = $"{id}@example.com",
            NormalizedUserName = $"{id}@EXAMPLE.COM".ToUpperInvariant(),
            Email = $"{id}@example.com",
            NormalizedEmail = $"{id}@EXAMPLE.COM".ToUpperInvariant(),
            SecurityStamp = securityStamp
        });
        await _dbContext.SaveChangesAsync();
        _dbContext.ChangeTracker.Clear();
    }

    private async Task UpdateStoredStampAsync(string id, string? newSecurityStamp)
    {
        await _dbContext.Users
            .Where(u => u.Id == id)
            .ExecuteUpdateAsync(s => s.SetProperty(u => u.SecurityStamp, newSecurityStamp));
        _dbContext.ChangeTracker.Clear();
    }

    private sealed class RecordingReadInterceptor : DbCommandInterceptor
    {
        public List<string> Commands { get; } = [];

        public void Reset() => Commands.Clear();

        public override InterceptionResult<DbDataReader> ReaderExecuting(
            DbCommand command,
            CommandEventData eventData,
            InterceptionResult<DbDataReader> result)
        {
            Record(command);
            return result;
        }

        public override ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(
            DbCommand command,
            CommandEventData eventData,
            InterceptionResult<DbDataReader> result,
            CancellationToken cancellationToken = default)
        {
            Record(command);
            return ValueTask.FromResult(result);
        }

        private void Record(DbCommand command)
        {
            if (command.CommandText.TrimStart().StartsWith("SELECT", StringComparison.OrdinalIgnoreCase))
            {
                Commands.Add(command.CommandText);
            }
        }
    }
}
