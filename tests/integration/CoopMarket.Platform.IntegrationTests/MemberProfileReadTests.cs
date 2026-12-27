using System.Collections.Concurrent;
using System.Data.Common;
using System.Diagnostics;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using CoopMarket.Api;
using CoopMarket.Api.Modules.Members;
using CoopMarket.Api.Modules.Members.Data;
using CoopMarket.Modules;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Time.Testing;
using Xunit.Abstractions;

namespace CoopMarket.Platform.IntegrationTests;

[Collection(SqlServerCollection.Name)]
public sealed class MemberProfileReadTests : IAsyncLifetime
{
    private static readonly FakeTimeProvider Clock = new(new DateTimeOffset(2026, 7, 1, 12, 0, 0, TimeSpan.Zero))
    {
        AutoAdvanceAmount = TimeSpan.FromSeconds(1)
    };

    private readonly ITestOutputHelper _output;
    private readonly SqlCommandProbe _probe = new();
    private readonly string _connectionString;
    private readonly WebApplicationFactory<CoopMarketApiEntryPoint> _factory;

    public MemberProfileReadTests(SqlServerFixture sqlServer, ITestOutputHelper output)
    {
        _output = output;
        _connectionString = sqlServer.ConnectionStringFor($"CoopMarket_{Guid.NewGuid():N}");
        _factory = new WebApplicationFactory<CoopMarketApiEntryPoint>().WithWebHostBuilder(builder =>
        {
            builder.UseEnvironment("Development");
            builder.UseSetting("Verification:EvidenceKey", ApiFactory.EvidenceKey);
            builder.UseSetting("AccountDeletion:ClientSecret", "only for tests");
            builder.UseSetting($"ConnectionStrings:{ModuleDatabaseExtensions.ConnectionName}", _connectionString);
            builder.UseTestAuthentication();
            builder.ConfigureTestServices(services =>
            {
                services.AddSingleton<TimeProvider>(Clock);
                services.ConfigureDbContext<MembersDbContext>(options => options.AddInterceptors(_probe));
            });
        });
    }

    public Task InitializeAsync() => Task.CompletedTask;

    public async Task DisposeAsync()
    {
        await _factory.DisposeAsync();
        await using var db = new MembersDbContext(
            new DbContextOptionsBuilder<MembersDbContext>().UseSqlServer(_connectionString).Options);
        await db.Database.EnsureDeletedAsync();
    }

    [Fact]
    public async Task Should_ExecuteAtMostThreeQueriesWithoutReadingFullName_When_ViewingAnotherActiveProfile()
    {
        (Guid aliceId, HttpClient alice) = await CreateMemberAsync("alice", "Ally", "Cork");
        (Guid bobId, HttpClient bob) = await CreateMemberAsync("bob", "Bobby", "Mullingar, Co. Westmeath");
        using (alice)
        using (bob)
        {
            await SeedProfileDataAsync(aliceId, bobId, extraVouches: 55);

            // Warm up once before measuring.
            using (HttpResponseMessage warm = await bob.GetAsync($"/api/v1/members/{aliceId}"))
                Assert.Equal(HttpStatusCode.OK, warm.StatusCode);

            _probe.Reset();
            var sw = Stopwatch.StartNew();
            using HttpResponseMessage response = await bob.GetAsync($"/api/v1/members/{aliceId}");
            sw.Stop();

            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            string[] commands = _probe.Snapshot();
            _output.WriteLine($"GET /api/v1/members/{{id}} executed {commands.Length} SQL command(s) in {sw.Elapsed.TotalMilliseconds:F2} ms");
            for (int i = 0; i < commands.Length; i++)
                _output.WriteLine($"--- Command {i + 1} ---\n{commands[i]}");

            // Measure 10 warm requests for latency benchmark reporting.
            var benchSw = Stopwatch.StartNew();
            const int iterations = 10;
            for (int i = 0; i < iterations; i++)
            {
                using HttpResponseMessage benchResponse = await bob.GetAsync($"/api/v1/members/{aliceId}");
                Assert.Equal(HttpStatusCode.OK, benchResponse.StatusCode);
            }
            benchSw.Stop();
            _output.WriteLine($"Average latency over {iterations} warm requests: {benchSw.Elapsed.TotalMilliseconds / iterations:F2} ms");

            Assert.True(commands.Length <= 3, $"Expected at most 3 SQL queries, but executed {commands.Length}.");
            Assert.All(commands, sql =>
                Assert.DoesNotContain("FullName", sql, StringComparison.OrdinalIgnoreCase));

            JsonElement profile = await response.Content.ReadFromJsonAsync<JsonElement>();
            Assert.Equal(aliceId, profile.GetProperty("id").GetGuid());
            Assert.Equal("Ally", profile.GetProperty("displayName").GetString());
            Assert.Equal("Cork", profile.GetProperty("area").GetString());
            Assert.False(profile.GetProperty("isYou").GetBoolean());
            Assert.True(profile.GetProperty("distanceKm").GetInt32() > 0);
            Assert.True(profile.GetProperty("isVerificationPending").GetBoolean());
            Assert.False(profile.GetProperty("isSuspended").GetBoolean());
            Assert.False(profile.GetProperty("canSuspend").GetBoolean());
            Assert.False(profile.GetProperty("isBlockedByYou").GetBoolean());

            JsonElement verification = profile.GetProperty("verification");
            Assert.Equal(JsonValueKind.String, verification.GetProperty("identityAtUtc").ValueKind);
            Assert.Equal(JsonValueKind.String, verification.GetProperty("addressAtUtc").ValueKind);
            Assert.True(verification.GetProperty("hasMoved").GetBoolean());

            JsonElement vouches = profile.GetProperty("vouches");
            Assert.Equal(56, vouches.GetProperty("count").GetInt32());
            Assert.Equal("Given", vouches.GetProperty("yours").GetString());
            JsonElement shown = vouches.GetProperty("shown");
            Assert.Equal(Vouches.MaxShown, shown.GetArrayLength());
            Assert.Equal(bobId, shown[0].GetProperty("authorId").GetGuid());
            Assert.Equal("Bobby", shown[0].GetProperty("authorName").GetString());
        }
    }

    [Fact]
    public async Task Should_PreserveVisibilityPrivacyAndVouchRules_When_ReadingProfiles()
    {
        (Guid aliceId, HttpClient alice) = await CreateMemberAsync("alice", "Ally", "Cork");
        (Guid bobId, HttpClient bob) = await CreateMemberAsync("bob", "Bobby", "Cork");
        (Guid carolId, HttpClient carol) = await CreateMemberAsync("carol", "Carol", "Cork");
        (Guid departedId, HttpClient departed) = await CreateMemberAsync("dave", "Dave", "Cork");
        using HttpClient admin = ClientFor("admin|api|SysAdmin");
        using HttpClient moderator = ClientFor("mod|api|Moderator");
        using (alice)
        using (bob)
        using (carol)
        using (departed)
        {
            // Verify Bob (so he can vouch) and keep Carol unverified.
            await WithDatabaseAsync(async db =>
            {
                DateTimeOffset now = Clock.GetUtcNow();
                var bobVerification = new Verification
                {
                    Id = Guid.NewGuid(),
                    MemberId = bobId,
                    Kind = VerificationKind.Identity,
                    SentAtUtc = now
                };
                bobVerification.Close(VerificationStatus.Approved, now, "admin");
                db.Verifications.Add(bobVerification);

                // Depart Dave (confirmed).
                db.Departures.Add(new Departure
                {
                    AccountId = "dave",
                    MemberId = departedId,
                    StartedAtUtc = now,
                    ConfirmedAtUtc = now
                });

                await db.SaveChangesAsync();
            });

            // 1. Departed member -> 404
            Assert.Equal(HttpStatusCode.NotFound, (await bob.GetAsync($"/api/v1/members/{departedId}")).StatusCode);

            // 2. Unverified viewer sees NeedsVerification; verified viewer sees Possible; self sees None.
            JsonElement asCarol = await carol.GetFromJsonAsync<JsonElement>($"/api/v1/members/{aliceId}");
            Assert.Equal("NeedsVerification", asCarol.GetProperty("vouches").GetProperty("yours").GetString());
            JsonElement asBob = await bob.GetFromJsonAsync<JsonElement>($"/api/v1/members/{aliceId}");
            Assert.Equal("Possible", asBob.GetProperty("vouches").GetProperty("yours").GetString());
            JsonElement asAlice = await alice.GetFromJsonAsync<JsonElement>($"/api/v1/members/{aliceId}");
            Assert.True(asAlice.GetProperty("isYou").GetBoolean());
            Assert.Equal(JsonValueKind.Null, asAlice.GetProperty("distanceKm").ValueKind);
            Assert.Equal("None", asAlice.GetProperty("vouches").GetProperty("yours").GetString());

            // 3. Reverse block: Alice blocks Bob; Bob vouches for Alice; Bob still sees his own vouch and isBlockedByYou = false; Carol sees 0 vouches.
            Assert.Equal(HttpStatusCode.NoContent, (await alice.PutAsync($"/api/v1/members/{bobId}/block", null)).StatusCode);
            Assert.Equal(HttpStatusCode.NoContent, (await bob.PutAsync($"/api/v1/members/{aliceId}/vouch", null)).StatusCode);

            JsonElement bobSeesAlice = await bob.GetFromJsonAsync<JsonElement>($"/api/v1/members/{aliceId}");
            Assert.False(bobSeesAlice.GetProperty("isBlockedByYou").GetBoolean());
            Assert.Equal(1, bobSeesAlice.GetProperty("vouches").GetProperty("count").GetInt32());
            Assert.Equal("Given", bobSeesAlice.GetProperty("vouches").GetProperty("yours").GetString());

            JsonElement carolSeesAlice = await carol.GetFromJsonAsync<JsonElement>($"/api/v1/members/{aliceId}");
            Assert.Equal(0, carolSeesAlice.GetProperty("vouches").GetProperty("count").GetInt32());

            JsonElement aliceSeesBob = await alice.GetFromJsonAsync<JsonElement>($"/api/v1/members/{bobId}");
            Assert.True(aliceSeesBob.GetProperty("isBlockedByYou").GetBoolean());
            Assert.Equal("None", aliceSeesBob.GetProperty("vouches").GetProperty("yours").GetString());

            // 4. Suspended profile visibility: hidden from Carol/Bob, visible to self, SysAdmin (canSuspend=true), Moderator (canSuspend=false).
            await WithDatabaseAsync(async db =>
            {
                db.Suspensions.Add(new Suspension
                {
                    Id = Guid.NewGuid(),
                    MemberId = aliceId,
                    StartedAtUtc = Clock.GetUtcNow(),
                    StartedBy = "admin",
                    Reason = "Policy violation"
                });
                await db.SaveChangesAsync();
            });

            _probe.Reset();
            Assert.Equal(HttpStatusCode.NotFound, (await carol.GetAsync($"/api/v1/members/{aliceId}")).StatusCode);
            Assert.Single(_probe.Snapshot());

            JsonElement selfSuspended = await alice.GetFromJsonAsync<JsonElement>($"/api/v1/members/{aliceId}");
            Assert.True(selfSuspended.GetProperty("isSuspended").GetBoolean());
            Assert.True(selfSuspended.GetProperty("isYou").GetBoolean());
            Assert.False(selfSuspended.GetProperty("canSuspend").GetBoolean());

            JsonElement adminSeesSuspended = await admin.GetFromJsonAsync<JsonElement>($"/api/v1/members/{aliceId}");
            Assert.True(adminSeesSuspended.GetProperty("isSuspended").GetBoolean());
            Assert.True(adminSeesSuspended.GetProperty("canSuspend").GetBoolean());

            JsonElement modSeesSuspended = await moderator.GetFromJsonAsync<JsonElement>($"/api/v1/members/{aliceId}");
            Assert.True(modSeesSuspended.GetProperty("isSuspended").GetBoolean());
            Assert.False(modSeesSuspended.GetProperty("canSuspend").GetBoolean());

            // Suspended viewer (Alice) viewing active Carol -> vouches.yours is None
            JsonElement suspendedViewer = await alice.GetFromJsonAsync<JsonElement>($"/api/v1/members/{carolId}");
            Assert.Equal("None", suspendedViewer.GetProperty("vouches").GetProperty("yours").GetString());
        }
    }

    [Fact]
    public async Task Should_UseCompositeIndexSeekOnVouches_When_QueryingProfileVouches()
    {
        (Guid aliceId, HttpClient alice) = await CreateMemberAsync("alice", "Ally", "Cork");
        (Guid bobId, HttpClient bob) = await CreateMemberAsync("bob", "Bobby", "Cork");
        using (alice)
        using (bob)
        {
            await SeedProfileDataAsync(aliceId, bobId, extraVouches: 60);

            // Execute EXPLAIN (SHOWPLAN_XML) on the exact SQL query that queries members.Vouches.
            _probe.Reset();
            using HttpResponseMessage response = await bob.GetAsync($"/api/v1/members/{aliceId}");
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);

            string vouchSql = Assert.Single(_probe.Snapshot(), sql =>
                sql.Contains("[members].[Vouches]", StringComparison.OrdinalIgnoreCase) ||
                sql.Contains("members.Vouches", StringComparison.OrdinalIgnoreCase));

            await using var connection = new SqlConnection(_connectionString);
            await connection.OpenAsync();
            await using (var setPlanOn = new SqlCommand("SET STATISTICS XML ON;", connection))
                await setPlanOn.ExecuteNonQueryAsync();

            await using var planCommand = new SqlCommand(vouchSql, connection);
            foreach (string param in ExtractParameterNames(vouchSql))
            {
                if (vouchSql.Contains($"TOP ({param})", StringComparison.OrdinalIgnoreCase))
                    planCommand.Parameters.AddWithValue(param, Vouches.MaxShown);
                else
                    planCommand.Parameters.AddWithValue(param, aliceId);
            }

            List<string> plans = [];
            await using (SqlDataReader reader = await planCommand.ExecuteReaderAsync())
            {
                // First result set is the query rows; second result set is the actual execution plan XML.
                while (await reader.NextResultAsync())
                {
                    while (await reader.ReadAsync())
                        plans.Add(reader.GetString(0));
                }
            }

            string planXml = string.Join("\n", plans);
            Assert.NotEmpty(planXml);
            _output.WriteLine(planXml);
            Assert.Contains("IX_Vouches_SubjectId_CreatedAtUtc_AuthorId", planXml, StringComparison.OrdinalIgnoreCase);
            Assert.Contains("Index Seek", planXml, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("PhysicalOp=\"Sort\"", planXml, StringComparison.OrdinalIgnoreCase);
        }
    }

    private static string[] ExtractParameterNames(string sql) =>
    [
        .. System.Text.RegularExpressions.Regex.Matches(sql, @"@p\d+|@__\w+")
            .Select(m => m.Value)
            .Distinct(StringComparer.OrdinalIgnoreCase)
    ];

    private async Task SeedProfileDataAsync(Guid targetId, Guid viewerId, int extraVouches)
    {
        await WithDatabaseAsync(async db =>
        {
            DateTimeOffset now = Clock.GetUtcNow();

            // Approved Identity + Approved Address (with different place so HasMoved = true) + Pending Verification (with encrypted FullName bytes)
            var identity = new Verification
            {
                Id = Guid.NewGuid(),
                MemberId = targetId,
                Kind = VerificationKind.Identity,
                SentAtUtc = now.AddDays(-10)
            };
            identity.Close(VerificationStatus.Approved, now.AddDays(-9), "admin");

            var address = new Verification
            {
                Id = Guid.NewGuid(),
                MemberId = targetId,
                Kind = VerificationKind.Address,
                Place = "Galway",
                SentAtUtc = now.AddDays(-8)
            };
            address.Close(VerificationStatus.Approved, now.AddDays(-7), "admin");

            var pending = new Verification
            {
                Id = Guid.NewGuid(),
                MemberId = targetId,
                Kind = VerificationKind.Address,
                Place = "Cork",
                SentAtUtc = now.AddHours(-1)
            };
            pending.Attach(new byte[4096], []);

            // Viewer has approved verification
            var viewerApproved = new Verification
            {
                Id = Guid.NewGuid(),
                MemberId = viewerId,
                Kind = VerificationKind.Identity,
                SentAtUtc = now.AddDays(-5)
            };
            viewerApproved.Close(VerificationStatus.Approved, now.AddDays(-4), "admin");

            db.Verifications.AddRange(identity, address, pending, viewerApproved);

            // Viewer's own vouch is the oldest so viewer-first ordering is genuinely exercised.
            db.Vouches.Add(new Vouch
            {
                AuthorId = viewerId,
                SubjectId = targetId,
                CreatedAtUtc = now.AddDays(-2)
            });

            // Add extra active authors + vouches
            for (int i = 0; i < extraVouches; i++)
            {
                var author = new Member
                {
                    Id = Guid.NewGuid(),
                    AccountId = $"vouch-author-{i}",
                    DisplayName = $"Voucher {i}",
                    JoinedAtUtc = now.AddDays(-30)
                };
                db.Members.Add(author);
                db.Vouches.Add(new Vouch
                {
                    AuthorId = author.Id,
                    SubjectId = targetId,
                    CreatedAtUtc = now.AddMinutes(-extraVouches + i)
                });
            }

            // Add 1 suspended author's vouch (should be excluded from count and shown)
            var suspendedAuthor = new Member
            {
                Id = Guid.NewGuid(),
                AccountId = "suspended-author",
                DisplayName = "Suspended Author",
                JoinedAtUtc = now.AddDays(-30)
            };
            db.Members.Add(suspendedAuthor);
            db.Suspensions.Add(new Suspension
            {
                Id = Guid.NewGuid(),
                MemberId = suspendedAuthor.Id,
                StartedAtUtc = now.AddDays(-1),
                StartedBy = "admin",
                Reason = "Test"
            });
            db.Vouches.Add(new Vouch
            {
                AuthorId = suspendedAuthor.Id,
                SubjectId = targetId,
                CreatedAtUtc = now
            });

            // Add 1 departed author's vouch (should be excluded)
            var departedAuthor = new Member
            {
                Id = Guid.NewGuid(),
                AccountId = "departed-author",
                DisplayName = "Departed Author",
                JoinedAtUtc = now.AddDays(-30)
            };
            db.Members.Add(departedAuthor);
            db.Departures.Add(new Departure
            {
                AccountId = departedAuthor.AccountId,
                MemberId = departedAuthor.Id,
                StartedAtUtc = now.AddDays(-1),
                ConfirmedAtUtc = now.AddHours(-12)
            });
            db.Vouches.Add(new Vouch
            {
                AuthorId = departedAuthor.Id,
                SubjectId = targetId,
                CreatedAtUtc = now
            });

            await db.SaveChangesAsync();
        });
    }

    private async Task<(Guid Id, HttpClient Client)> CreateMemberAsync(string account, string displayName, string place)
    {
        HttpClient client = ClientFor($"{account}|api");
        using HttpResponseMessage create = await client.PutAsJsonAsync("/api/v1/members/me", new { displayName });
        Assert.Equal(HttpStatusCode.OK, create.StatusCode);
        JsonElement profile = await create.Content.ReadFromJsonAsync<JsonElement>();
        using HttpResponseMessage area = await client.PutAsJsonAsync("/api/v1/members/me/area", new { place });
        Assert.Equal(HttpStatusCode.OK, area.StatusCode);
        return (profile.GetProperty("id").GetGuid(), client);
    }

    private HttpClient ClientFor(string user)
    {
        HttpClient client = _factory.CreateClient();
        client.DefaultRequestHeaders.Authorization = new(TestAuthHandler.SchemeName, user);
        return client;
    }

    private async Task WithDatabaseAsync(Func<MembersDbContext, Task> action)
    {
        await using AsyncServiceScope scope = _factory.Services.CreateAsyncScope();
        await action(scope.ServiceProvider.GetRequiredService<MembersDbContext>());
    }

    private sealed class SqlCommandProbe : DbCommandInterceptor
    {
        private readonly ConcurrentQueue<string> _commands = new();

        public void Reset() => _commands.Clear();

        public string[] Snapshot() => [.. _commands];

        public override InterceptionResult<DbDataReader> ReaderExecuting(
            DbCommand command, CommandEventData eventData, InterceptionResult<DbDataReader> result)
        {
            _commands.Enqueue(command.CommandText);
            return result;
        }

        public override ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(
            DbCommand command, CommandEventData eventData, InterceptionResult<DbDataReader> result,
            CancellationToken cancellationToken = default)
        {
            _commands.Enqueue(command.CommandText);
            return new ValueTask<InterceptionResult<DbDataReader>>(result);
        }

        public override InterceptionResult<object> ScalarExecuting(
            DbCommand command, CommandEventData eventData, InterceptionResult<object> result)
        {
            _commands.Enqueue(command.CommandText);
            return result;
        }

        public override ValueTask<InterceptionResult<object>> ScalarExecutingAsync(
            DbCommand command, CommandEventData eventData, InterceptionResult<object> result,
            CancellationToken cancellationToken = default)
        {
            _commands.Enqueue(command.CommandText);
            return new ValueTask<InterceptionResult<object>>(result);
        }
    }
}
