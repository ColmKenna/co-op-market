using System.Data.Common;
using System.Security.Claims;
using CoopMarket.Api.Modules.Exchanges;
using CoopMarket.Api.Modules.Exchanges.Data;
using CoopMarket.Api.Modules.Members;
using CoopMarket.Api.Modules.Members.Data;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using Claim = CoopMarket.Api.Modules.Exchanges.Data.Claim;

namespace CoopMarket.Api.UnitTests;

public sealed class LookupOptimizationTests
{
    private const string UnusedSqlServer = "Server=127.0.0.1,1;Database=Unused;Connect Timeout=1";

    [Theory]
    [InlineData("GET")]
    [InlineData("HEAD")]
    [InlineData("OPTIONS")]
    public async Task Should_NotExecuteSql_When_SuspensionGateHandlesReadRequest(string method)
    {
        var interceptor = new CountingCommandInterceptor();
        (RequestDelegate pipeline, ServiceProvider services) = BuildSuspensionGatePipeline(interceptor);
        await using (services)
        {
            var context = new DefaultHttpContext
            {
                RequestServices = services,
                User = new ClaimsPrincipal(new ClaimsIdentity([new System.Security.Claims.Claim("sub", "alice")], "test"))
            };
            context.Request.Method = method;
            context.SetEndpoint(new Endpoint(_ => Task.CompletedTask, EndpointMetadataCollection.Empty, "read"));

            await pipeline(context);

            Assert.Equal(200, context.Response.StatusCode);
            Assert.Equal(0, interceptor.CommandCount);
        }
    }

    [Fact]
    public async Task Should_NotExecuteSql_When_SuspensionGateHandlesWriteEndpointWithBothOptOuts()
    {
        var interceptor = new CountingCommandInterceptor();
        (RequestDelegate pipeline, ServiceProvider services) = BuildSuspensionGatePipeline(interceptor);
        await using (services)
        {
            var context = new DefaultHttpContext
            {
                RequestServices = services,
                User = new ClaimsPrincipal(new ClaimsIdentity([new System.Security.Claims.Claim("sub", "alice")], "test"))
            };
            context.Request.Method = HttpMethods.Post;
            context.SetEndpoint(new Endpoint(
                _ => Task.CompletedTask,
                new EndpointMetadataCollection(new AllowedWhileLeaving(), new AllowedWhileSuspended()),
                "opt-out-write"));

            await pipeline(context);

            Assert.Equal(200, context.Response.StatusCode);
            Assert.Equal(0, interceptor.CommandCount);
        }
    }

    private static (RequestDelegate Pipeline, ServiceProvider Services) BuildSuspensionGatePipeline(
        CountingCommandInterceptor interceptor)
    {
        var collection = new ServiceCollection();
        collection.AddSingleton(TimeProvider.System);
        collection.AddDbContext<MembersDbContext>(options => options.UseSqlServer(UnusedSqlServer).AddInterceptors(interceptor));
        collection.AddScoped<MemberProfiles>();
        collection.AddScoped<IMemberDirectory>(sp => sp.GetRequiredService<MemberProfiles>());
        ServiceProvider services = collection.BuildServiceProvider();

        var app = new ApplicationBuilder(services);
        app.UseSuspensionGate();
        app.Run(context =>
        {
            context.Response.StatusCode = StatusCodes.Status200OK;
            return Task.CompletedTask;
        });
        return (app.Build(), services);
    }

    [Fact]
    public async Task Should_NotExecuteSql_When_FindNamesAsyncGivenEmptyIds()
    {
        var interceptor = new CountingCommandInterceptor();
        DbContextOptions<MembersDbContext> options = new DbContextOptionsBuilder<MembersDbContext>()
            .UseSqlServer(UnusedSqlServer)
            .AddInterceptors(interceptor)
            .Options;
        await using var db = new MembersDbContext(options);
        IMemberDirectory directory = new MemberProfiles(db, TimeProvider.System);

        Dictionary<Guid, string> result = await directory.FindNamesAsync([], CancellationToken.None);

        Assert.Empty(result);
        Assert.Equal(0, interceptor.CommandCount);
    }

    [Fact]
    public async Task Should_NotExecuteSql_When_ReviewsFindAsyncGivenEmptyMemberIds()
    {
        var interceptor = new CountingCommandInterceptor();
        DbContextOptions<ExchangesDbContext> options = new DbContextOptionsBuilder<ExchangesDbContext>()
            .UseSqlServer(UnusedSqlServer)
            .AddInterceptors(interceptor)
            .Options;
        await using var db = new ExchangesDbContext(options);
        var reviews = new Reviews(db, null!, null!, TimeProvider.System);

        Dictionary<Guid, ReviewSummary> result = await reviews.FindAsync([], CancellationToken.None);

        Assert.Empty(result);
        Assert.Equal(0, interceptor.CommandCount);
    }

    [Fact]
    public async Task Should_NotExecuteSql_When_VerificationsFindAsyncGivenEmptyMemberIds()
    {
        var interceptor = new CountingCommandInterceptor();
        DbContextOptions<MembersDbContext> options = new DbContextOptionsBuilder<MembersDbContext>()
            .UseSqlServer(UnusedSqlServer)
            .AddInterceptors(interceptor)
            .Options;
        await using var db = new MembersDbContext(options);
        var verifications = new Verifications(db, null!, null!, TimeProvider.System);

        Dictionary<Guid, VerificationSummary> result = await verifications.FindAsync([], CancellationToken.None);

        Assert.Empty(result);
        Assert.Equal(0, interceptor.CommandCount);
    }

    [Fact]
    public async Task Should_NotExecuteSql_When_ClaimsFindPhotoIdsAsyncGivenEmptyClaims()
    {
        var interceptor = new CountingCommandInterceptor();
        DbContextOptions<ExchangesDbContext> options = new DbContextOptionsBuilder<ExchangesDbContext>()
            .UseSqlServer(UnusedSqlServer)
            .AddInterceptors(interceptor)
            .Options;
        await using var db = new ExchangesDbContext(options);
        var claims = new Claims(db, null!, null!, TimeProvider.System);

        ILookup<Guid, Guid> result = await claims.FindPhotoIdsAsync([], CancellationToken.None);

        Assert.Empty(result);
        Assert.Equal(0, interceptor.CommandCount);
    }

    [Fact]
    public async Task Should_NotExecuteSql_When_ClaimsFindPhotoIdsAsyncGivenClaimsWithoutStatements()
    {
        var interceptor = new CountingCommandInterceptor();
        DbContextOptions<ExchangesDbContext> options = new DbContextOptionsBuilder<ExchangesDbContext>()
            .UseSqlServer(UnusedSqlServer)
            .AddInterceptors(interceptor)
            .Options;
        await using var db = new ExchangesDbContext(options);
        var claims = new Claims(db, null!, null!, TimeProvider.System);
        var claim = new Claim
        {
            Id = Guid.NewGuid(),
            ExchangeId = Guid.NewGuid(),
            Kind = ClaimKind.Damaged,
            RaisedAtUtc = DateTimeOffset.UnixEpoch,
            Wanted = "Mend it",
            WantedId = Guid.NewGuid()
        };

        ILookup<Guid, Guid> result = await claims.FindPhotoIdsAsync([claim], CancellationToken.None);

        Assert.Empty(result);
        Assert.Equal(0, interceptor.CommandCount);
    }

    private sealed class CountingCommandInterceptor : DbCommandInterceptor
    {
        private int _commandCount;

        public int CommandCount => Volatile.Read(ref _commandCount);

        public override InterceptionResult<DbDataReader> ReaderExecuting(
            DbCommand command, CommandEventData eventData, InterceptionResult<DbDataReader> result)
        {
            Interlocked.Increment(ref _commandCount);
            throw new InvalidOperationException($"Unexpected SQL command: {command.CommandText}");
        }

        public override ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(
            DbCommand command, CommandEventData eventData, InterceptionResult<DbDataReader> result,
            CancellationToken cancellationToken = default)
        {
            Interlocked.Increment(ref _commandCount);
            throw new InvalidOperationException($"Unexpected SQL command: {command.CommandText}");
        }
    }
}
