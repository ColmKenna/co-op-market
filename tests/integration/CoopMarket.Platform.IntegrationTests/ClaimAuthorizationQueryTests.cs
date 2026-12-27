using System.Collections.Concurrent;
using System.Data.Common;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using CoopMarket.Api.Modules.Exchanges.Data;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;

namespace CoopMarket.Platform.IntegrationTests;

/// <summary>Verifies that claim authorization helpers use lightweight SQL projections instead of full aggregate loads.</summary>
[Collection(SqlServerCollection.Name)]
public sealed class ClaimAuthorizationQueryTests : BorrowedLadderTests
{
    private readonly SqlCaptureInterceptor _exchangesSql;
    private HttpClient _moderator = null!;

    public ClaimAuthorizationQueryTests(SqlServerFixture sqlServer)
        : this(sqlServer, new SqlCaptureInterceptor())
    {
    }

    private ClaimAuthorizationQueryTests(SqlServerFixture sqlServer, SqlCaptureInterceptor exchangesSql)
        : base(sqlServer, services =>
        {
            services.AddHttpContextAccessor();
            services.ConfigureDbContext<ExchangesDbContext>((sp, options) =>
            {
                exchangesSql.Attach(sp.GetRequiredService<IHttpContextAccessor>());
                options.AddInterceptors(exchangesSql);
            });
        })
    {
        _exchangesSql = exchangesSql;
    }

    public override async Task InitializeAsync()
    {
        await base.InitializeAsync();
        await HandOverAsync();
        _moderator = SignInAs("mod", "Moderator");
    }

    [Fact]
    public async Task Should_UseSingleLightweightAuthorizationQuery_For_MemberPhotoDownloadsAndSixPhotoGallery()
    {
        Assert.Equal(HttpStatusCode.NoContent, await RaiseAsync(photos: [Photo(), Photo(), Photo()]));
        Assert.Equal(HttpStatusCode.NoContent, await DisputeAsync(Bob, photos: [Photo(), Photo(), Photo()]));

        // Detail view still loads the full Claim once (3 split queries + 1 photo IDs query) without an extra auth round-trip.
        (JsonElement detail, IReadOnlyList<string> detailSql) = await CaptureAsync(() => ClaimAsync(Alice));
        Assert.Equal(4, detailSql.Count);

        Guid[] photoIds =
        [
            .. detail.GetProperty("statements").EnumerateArray()
                .SelectMany(statement => statement.GetProperty("photoIds").EnumerateArray())
                .Select(id => id.GetGuid())
        ];
        Assert.Equal(6, photoIds.Length);

        // 6 photo downloads run 6 lightweight auth queries + 6 photo reads (12 total) instead of 18 auth queries (24 total).
        int totalAuthQueries = 0;
        foreach (Guid photoId in photoIds)
        {
            (HttpResponseMessage response, IReadOnlyList<string> sql) =
                await CaptureAsync(() => Alice.GetAsync($"/api/v1/claims/{ClaimId}/photos/{photoId}"));
            using (response)
            {
                Assert.Equal(HttpStatusCode.OK, response.StatusCode);
                Assert.True(response.Headers.CacheControl?.NoStore);
            }

            Assert.Equal(2, sql.Count);
            AssertLightweightPartiesQuery(sql[0]);
            Assert.Contains("[exchanges].[ClaimPhotos]", sql[1], StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain(sql, command => command.Contains("[exchanges].[ClaimQuestions]", StringComparison.OrdinalIgnoreCase));
            totalAuthQueries++;
        }

        Assert.Equal(6, totalAuthQueries);

        // Missing claim -> 404 NotFound with 1 lightweight query.
        (HttpStatusCode missingStatus, IReadOnlyList<string> missingSql) =
            await CaptureAsync(() => StatusOfAsync(Alice.GetAsync($"/api/v1/claims/{Guid.NewGuid()}/photos/{photoIds[0]}")));
        Assert.Equal(HttpStatusCode.NotFound, missingStatus);
        AssertLightweightPartiesQuery(Assert.Single(missingSql));

        // Non-party member -> 403 Forbidden with 1 lightweight query.
        (HttpStatusCode forbiddenStatus, IReadOnlyList<string> forbiddenSql) =
            await CaptureAsync(() => StatusOfAsync(Carol.GetAsync($"/api/v1/claims/{ClaimId}/photos/{photoIds[0]}")));
        Assert.Equal(HttpStatusCode.Forbidden, forbiddenStatus);
        AssertLightweightPartiesQuery(Assert.Single(forbiddenSql));
    }

    [Fact]
    public async Task Should_UseSingleLightweightAuthorizationQuery_For_MemberClaimWriteActions()
    {
        Assert.Equal(HttpStatusCode.NoContent, await RaiseAsync());

        // AskAsync (PUT /wanted): 404, 403, 400 each execute 1 lightweight query; 204 executes 1 lightweight auth query before mutation.
        (HttpStatusCode missingAsk, IReadOnlyList<string> missingAskSql) =
            await CaptureAsync(() => StatusOfAsync(Alice.PutAsJsonAsync($"/api/v1/claims/{Guid.NewGuid()}/wanted", new { wanted = "Pay 20" })));
        Assert.Equal(HttpStatusCode.NotFound, missingAsk);
        AssertLightweightPartiesQuery(Assert.Single(missingAskSql));

        (HttpStatusCode forbiddenAsk, IReadOnlyList<string> forbiddenAskSql) =
            await CaptureAsync(() => AskForAsync(Bob, "Pay 20"));
        Assert.Equal(HttpStatusCode.Forbidden, forbiddenAsk);
        AssertLightweightPartiesQuery(Assert.Single(forbiddenAskSql));

        (HttpStatusCode invalidAsk, IReadOnlyList<string> invalidAskSql) =
            await CaptureAsync(() => StatusOfAsync(Alice.PutAsJsonAsync($"/api/v1/claims/{ClaimId}/wanted", new { wanted = " " })));
        Assert.Equal(HttpStatusCode.BadRequest, invalidAsk);
        AssertLightweightPartiesQuery(Assert.Single(invalidAskSql));

        (HttpStatusCode okAsk, IReadOnlyList<string> okAskSql) =
            await CaptureAsync(() => AskForAsync(Alice, "Pay 20 euro"));
        Assert.Equal(HttpStatusCode.NoContent, okAsk);
        AssertLightweightPartiesQuery(okAskSql[0]);
        AssertNoStatementSelect(okAskSql);

        // DisputeAsync (PUT /statements/{statementId}): 404, 403, 400 each execute 1 lightweight query; 204 has no statement SELECT.
        (HttpStatusCode missingDispute, IReadOnlyList<string> missingDisputeSql) = await CaptureAsync(async () =>
        {
            using MultipartFormDataContent form = Form("Disagree", photos: null);
            return await StatusOfAsync(Bob.PutAsync($"/api/v1/claims/{Guid.NewGuid()}/statements/{Guid.NewGuid()}", form));
        });
        Assert.Equal(HttpStatusCode.NotFound, missingDispute);
        AssertLightweightPartiesQuery(Assert.Single(missingDisputeSql));

        (HttpStatusCode forbiddenDispute, IReadOnlyList<string> forbiddenDisputeSql) =
            await CaptureAsync(() => DisputeAsync(Alice));
        Assert.Equal(HttpStatusCode.Forbidden, forbiddenDispute);
        AssertLightweightPartiesQuery(Assert.Single(forbiddenDisputeSql));

        (HttpStatusCode invalidDispute, IReadOnlyList<string> invalidDisputeSql) =
            await CaptureAsync(() => StatusOfAsync(TryDisputeAsync(Bob, text: " ")));
        Assert.Equal(HttpStatusCode.BadRequest, invalidDispute);
        AssertLightweightPartiesQuery(Assert.Single(invalidDisputeSql));

        (HttpStatusCode okDispute, IReadOnlyList<string> okDisputeSql) =
            await CaptureAsync(() => DisputeAsync(Bob));
        Assert.Equal(HttpStatusCode.NoContent, okDispute);
        AssertLightweightPartiesQuery(okDisputeSql[0]);
        AssertNoStatementSelect(okDisputeSql);

        // AcceptAsync (POST /acceptance): 404, 403 each execute 1 lightweight query; 204 has no statement SELECT.
        Guid wantedId = await WantedIdAsync();
        (HttpStatusCode missingAccept, IReadOnlyList<string> missingAcceptSql) =
            await CaptureAsync(() => StatusOfAsync(Bob.PostAsJsonAsync($"/api/v1/claims/{Guid.NewGuid()}/acceptance", new { wantedId })));
        Assert.Equal(HttpStatusCode.NotFound, missingAccept);
        AssertLightweightPartiesQuery(Assert.Single(missingAcceptSql));

        (HttpStatusCode forbiddenAccept, IReadOnlyList<string> forbiddenAcceptSql) =
            await CaptureAsync(() => AcceptAsync(Alice, wantedId));
        Assert.Equal(HttpStatusCode.Forbidden, forbiddenAccept);
        AssertLightweightPartiesQuery(Assert.Single(forbiddenAcceptSql));

        (HttpStatusCode okAccept, IReadOnlyList<string> okAcceptSql) =
            await CaptureAsync(() => AcceptAsync(Bob, wantedId));
        Assert.Equal(HttpStatusCode.NoContent, okAccept);
        AssertLightweightPartiesQuery(okAcceptSql[0]);
        AssertNoStatementSelect(okAcceptSql);

        // WithdrawAsync (POST /withdrawal) on a fresh Lost claim: 404, 403 -> 1 query; 204 -> lightweight auth + mutation; 409 on closed claim.
        Guid secondClaimId = Guid.NewGuid();
        Assert.Equal(HttpStatusCode.NoContent, await RaiseAsync(kind: "Lost", id: secondClaimId));

        (HttpStatusCode missingWithdraw, IReadOnlyList<string> missingWithdrawSql) =
            await CaptureAsync(() => StatusOfAsync(Alice.PostAsync($"/api/v1/claims/{Guid.NewGuid()}/withdrawal", null)));
        Assert.Equal(HttpStatusCode.NotFound, missingWithdraw);
        AssertLightweightPartiesQuery(Assert.Single(missingWithdrawSql));

        (HttpStatusCode forbiddenWithdraw, IReadOnlyList<string> forbiddenWithdrawSql) =
            await CaptureAsync(() => StatusOfAsync(Bob.PostAsync($"/api/v1/claims/{secondClaimId}/withdrawal", null)));
        Assert.Equal(HttpStatusCode.Forbidden, forbiddenWithdraw);
        AssertLightweightPartiesQuery(Assert.Single(forbiddenWithdrawSql));

        (HttpStatusCode okWithdraw, IReadOnlyList<string> okWithdrawSql) =
            await CaptureAsync(() => StatusOfAsync(Alice.PostAsync($"/api/v1/claims/{secondClaimId}/withdrawal", null)));
        Assert.Equal(HttpStatusCode.NoContent, okWithdraw);
        AssertLightweightPartiesQuery(okWithdrawSql[0]);
        AssertNoStatementSelect(okWithdrawSql);

        (HttpStatusCode conflictAsk, IReadOnlyList<string> conflictAskSql) =
            await CaptureAsync(() => StatusOfAsync(Alice.PutAsJsonAsync($"/api/v1/claims/{secondClaimId}/wanted", new { wanted = "Too late" })));
        Assert.Equal(HttpStatusCode.Conflict, conflictAsk);
        AssertLightweightPartiesQuery(conflictAskSql[0]);
        AssertNoStatementSelect(conflictAskSql);
    }

    [Fact]
    public async Task Should_UseSingleRowQuestionProjection_For_MemberAnswerAction()
    {
        Assert.Equal(HttpStatusCode.NoContent, await RaiseAsync());
        Assert.Equal(HttpStatusCode.NoContent, await DisputeAsync(Bob));

        Guid toAlice = Guid.NewGuid();
        Guid toBob = Guid.NewGuid();
        Assert.Equal(HttpStatusCode.NoContent, await StatusOfAsync(_moderator.PutAsJsonAsync(
            $"/api/v1/moderation/claims/{ClaimId}/questions/{toAlice}", new { of = "Owner", text = "When did it break?" })));
        Assert.Equal(HttpStatusCode.NoContent, await StatusOfAsync(_moderator.PutAsJsonAsync(
            $"/api/v1/moderation/claims/{ClaimId}/questions/{toBob}", new { of = "Borrower", text = "Was it already cracked?" })));

        // Missing claim -> 404 NotFound with 1 lightweight query.
        (HttpStatusCode missingClaim, IReadOnlyList<string> missingClaimSql) =
            await CaptureAsync(() => StatusOfAsync(Alice.PutAsJsonAsync($"/api/v1/claims/{Guid.NewGuid()}/answers/{toAlice}", new { answer = "Last May" })));
        Assert.Equal(HttpStatusCode.NotFound, missingClaim);
        AssertLightweightPartiesQuery(Assert.Single(missingClaimSql));

        // Non-party -> 403 Forbidden with 1 lightweight query.
        (HttpStatusCode nonParty, IReadOnlyList<string> nonPartySql) =
            await CaptureAsync(() => StatusOfAsync(Carol.PutAsJsonAsync($"/api/v1/claims/{ClaimId}/answers/{toAlice}", new { answer = "Last May" })));
        Assert.Equal(HttpStatusCode.Forbidden, nonParty);
        AssertLightweightPartiesQuery(Assert.Single(nonPartySql));

        // Missing question -> 404 NotFound with 2 single-row queries (claim parties + targeted question MemberId).
        (HttpStatusCode missingQuestion, IReadOnlyList<string> missingQuestionSql) =
            await CaptureAsync(() => StatusOfAsync(Alice.PutAsJsonAsync($"/api/v1/claims/{ClaimId}/answers/{Guid.NewGuid()}", new { answer = "Last May" })));
        Assert.Equal(HttpStatusCode.NotFound, missingQuestion);
        Assert.Equal(2, missingQuestionSql.Count);
        AssertLightweightPartiesQuery(missingQuestionSql[0]);
        AssertSingleRowQuestionQuery(missingQuestionSql[1]);

        // Wrong party answering another member's question -> 403 Forbidden with 2 single-row queries.
        (HttpStatusCode wrongMember, IReadOnlyList<string> wrongMemberSql) =
            await CaptureAsync(() => StatusOfAsync(Bob.PutAsJsonAsync($"/api/v1/claims/{ClaimId}/answers/{toAlice}", new { answer = "Not mine" })));
        Assert.Equal(HttpStatusCode.Forbidden, wrongMember);
        Assert.Equal(2, wrongMemberSql.Count);
        AssertLightweightPartiesQuery(wrongMemberSql[0]);
        AssertSingleRowQuestionQuery(wrongMemberSql[1]);

        // Invalid answer -> 400 BadRequest with 2 single-row queries, no statements loaded.
        (HttpStatusCode invalidAnswer, IReadOnlyList<string> invalidAnswerSql) =
            await CaptureAsync(() => StatusOfAsync(Alice.PutAsJsonAsync($"/api/v1/claims/{ClaimId}/answers/{toAlice}", new { answer = " " })));
        Assert.Equal(HttpStatusCode.BadRequest, invalidAnswer);
        Assert.Equal(2, invalidAnswerSql.Count);
        AssertLightweightPartiesQuery(invalidAnswerSql[0]);
        AssertSingleRowQuestionQuery(invalidAnswerSql[1]);

        // Valid answer -> 204 NoContent; authorization does not load statements or unrelated questions.
        (HttpStatusCode okAnswer, IReadOnlyList<string> okAnswerSql) =
            await CaptureAsync(() => StatusOfAsync(Alice.PutAsJsonAsync($"/api/v1/claims/{ClaimId}/answers/{toAlice}", new { answer = "Last May" })));
        Assert.Equal(HttpStatusCode.NoContent, okAnswer);
        AssertLightweightPartiesQuery(okAnswerSql[0]);
        AssertSingleRowQuestionQuery(okAnswerSql[1]);
        AssertNoStatementSelect(okAnswerSql);
    }

    [Fact]
    public async Task Should_UseSingleLightweightAuthorizationQuery_For_ModeratorPhotoAndWriteActions()
    {
        Assert.Equal(HttpStatusCode.NoContent, await WriteAsync(Bob, "Is it at the shed?"));
        Assert.Equal(HttpStatusCode.NoContent, await RaiseAsync(photos: [Photo(), Photo(), Photo()]));
        Assert.Equal(HttpStatusCode.NoContent, await DisputeAsync(Bob, photos: [Photo(), Photo(), Photo()]));

        // Moderator detail view still loads ClaimFile once (5 ExchangesDbContext queries) without an extra auth round-trip.
        (JsonElement detail, IReadOnlyList<string> detailSql) =
            await CaptureAsync(() => _moderator.GetFromJsonAsync<JsonElement>($"/api/v1/moderation/claims/{ClaimId}"));
        Assert.Equal(5, detailSql.Count);

        Guid[] photoIds =
        [
            .. detail.GetProperty("statements").EnumerateArray()
                .SelectMany(statement => statement.GetProperty("photoIds").EnumerateArray())
                .Select(id => id.GetGuid())
        ];
        Assert.Equal(6, photoIds.Length);

        // 6 moderator photo downloads run 6 lightweight auth queries + 6 photo reads (12 total) instead of 30 auth queries (36 total).
        int totalAuthQueries = 0;
        foreach (Guid photoId in photoIds)
        {
            (HttpResponseMessage response, IReadOnlyList<string> sql) =
                await CaptureAsync(() => _moderator.GetAsync($"/api/v1/moderation/claims/{ClaimId}/photos/{photoId}"));
            using (response)
            {
                Assert.Equal(HttpStatusCode.OK, response.StatusCode);
                Assert.True(response.Headers.CacheControl?.NoStore);
            }

            Assert.Equal(2, sql.Count);
            AssertLightweightPartiesQuery(sql[0]);
            Assert.Contains("[exchanges].[ClaimPhotos]", sql[1], StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain(sql, command => command.Contains("[exchanges].[Messages]", StringComparison.OrdinalIgnoreCase));
            Assert.DoesNotContain(sql, command => command.Contains("[exchanges].[ClaimQuestions]", StringComparison.OrdinalIgnoreCase));
            totalAuthQueries++;
        }

        Assert.Equal(6, totalAuthQueries);

        // Missing claim -> 404 NotFound with 1 lightweight query (instead of 5).
        (HttpStatusCode missingPhoto, IReadOnlyList<string> missingPhotoSql) =
            await CaptureAsync(() => StatusOfAsync(_moderator.GetAsync($"/api/v1/moderation/claims/{Guid.NewGuid()}/photos/{photoIds[0]}")));
        Assert.Equal(HttpStatusCode.NotFound, missingPhoto);
        AssertLightweightPartiesQuery(Assert.Single(missingPhotoSql));

        // Moderator who is a party -> 403 Forbidden with 1 lightweight query (instead of 5).
        HttpClient moderatingBob = SignInAs("bob", "Moderator");
        (HttpStatusCode partyForbidden, IReadOnlyList<string> partyForbiddenSql) =
            await CaptureAsync(() => StatusOfAsync(moderatingBob.PostAsync($"/api/v1/moderation/claims/{ClaimId}/conversation", null)));
        Assert.Equal(HttpStatusCode.Forbidden, partyForbidden);
        AssertLightweightPartiesQuery(Assert.Single(partyForbiddenSql));

        // OpenConversationAsync -> 200 OK with 2 ExchangesDbContext queries (1 auth + 1 conversation read) instead of 6.
        (HttpResponseMessage conversation, IReadOnlyList<string> conversationSql) =
            await CaptureAsync(() => _moderator.PostAsync($"/api/v1/moderation/claims/{ClaimId}/conversation", null));
        using (conversation)
        {
            Assert.Equal(HttpStatusCode.OK, conversation.StatusCode);
            Assert.Contains("Is it at the shed?", await conversation.Content.ReadAsStringAsync());
        }

        Assert.Equal(2, conversationSql.Count);
        AssertLightweightPartiesQuery(conversationSql[0]);
        Assert.Contains("[exchanges].[Messages]", conversationSql[1], StringComparison.OrdinalIgnoreCase);
        AssertNoStatementSelect(conversationSql);
        Assert.DoesNotContain(conversationSql, command => command.Contains("[exchanges].[ClaimPhotos]", StringComparison.OrdinalIgnoreCase));
        Assert.DoesNotContain(conversationSql, command => command.Contains("[exchanges].[ClaimQuestions]", StringComparison.OrdinalIgnoreCase));

        // Moderator AskAsync: 400 executes 1 lightweight query; 204 executes 1 lightweight auth query before mutation.
        (HttpStatusCode invalidQuestion, IReadOnlyList<string> invalidQuestionSql) =
            await CaptureAsync(() => StatusOfAsync(_moderator.PutAsJsonAsync(
                $"/api/v1/moderation/claims/{ClaimId}/questions/{Guid.NewGuid()}", new { text = " " })));
        Assert.Equal(HttpStatusCode.BadRequest, invalidQuestion);
        AssertLightweightPartiesQuery(Assert.Single(invalidQuestionSql));

        (HttpStatusCode okQuestion, IReadOnlyList<string> okQuestionSql) =
            await CaptureAsync(() => StatusOfAsync(_moderator.PutAsJsonAsync(
                $"/api/v1/moderation/claims/{ClaimId}/questions/{Guid.NewGuid()}", new { of = "Owner", text = "When was it cracked?" })));
        Assert.Equal(HttpStatusCode.NoContent, okQuestion);
        AssertLightweightPartiesQuery(okQuestionSql[0]);
        AssertNoStatementSelect(okQuestionSql);
        Assert.DoesNotContain(okQuestionSql, command => command.Contains("[exchanges].[ClaimPhotos]", StringComparison.OrdinalIgnoreCase));
        Assert.DoesNotContain(okQuestionSql, command => command.Contains("[exchanges].[Messages]", StringComparison.OrdinalIgnoreCase));

        // Moderator DecideAsync: 400 executes 1 lightweight query; 204 executes 1 lightweight auth query before mutation.
        int steps = (await _moderator.GetFromJsonAsync<JsonElement>($"/api/v1/moderation/claims/{ClaimId}")).GetProperty("steps").GetInt32();
        (HttpStatusCode invalidDecision, IReadOnlyList<string> invalidDecisionSql) =
            await CaptureAsync(() => StatusOfAsync(_moderator.PostAsJsonAsync(
                $"/api/v1/moderation/claims/{ClaimId}/decision", new { reason = " ", steps })));
        Assert.Equal(HttpStatusCode.BadRequest, invalidDecision);
        AssertLightweightPartiesQuery(Assert.Single(invalidDecisionSql));

        Clock.Advance(TimeSpan.FromDays(7));
        (HttpStatusCode okDecision, IReadOnlyList<string> okDecisionSql) =
            await CaptureAsync(() => StatusOfAsync(_moderator.PostAsJsonAsync(
                $"/api/v1/moderation/claims/{ClaimId}/decision", new { decision = "Nobody", reason = "Normal wear", steps })));
        Assert.Equal(HttpStatusCode.NoContent, okDecision);
        AssertLightweightPartiesQuery(okDecisionSql[0]);
        AssertNoStatementSelect(okDecisionSql);
        Assert.DoesNotContain(okDecisionSql, command => command.Contains("[exchanges].[ClaimPhotos]", StringComparison.OrdinalIgnoreCase));
        Assert.DoesNotContain(okDecisionSql, command => command.Contains("[exchanges].[Messages]", StringComparison.OrdinalIgnoreCase));

        // Closed claim -> OpenConversationAsync returns 409 Conflict with 1 lightweight query (instead of 5).
        (HttpStatusCode closedConversation, IReadOnlyList<string> closedConversationSql) =
            await CaptureAsync(() => StatusOfAsync(_moderator.PostAsync($"/api/v1/moderation/claims/{ClaimId}/conversation", null)));
        Assert.Equal(HttpStatusCode.Conflict, closedConversation);
        AssertLightweightPartiesQuery(Assert.Single(closedConversationSql));
    }

    private async Task<(T Result, IReadOnlyList<string> Sql)> CaptureAsync<T>(Func<Task<T>> action)
    {
        _exchangesSql.Reset();
        T result = await action();
        return (result, _exchangesSql.Snapshot());
    }

    private static void AssertLightweightPartiesQuery(string sql)
    {
        Assert.Contains("[exchanges].[Claims]", sql, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("[SharerId]", sql, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("[SeekerId]", sql, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("[exchanges].[ClaimStatements]", sql, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("[exchanges].[ClaimQuestions]", sql, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("[exchanges].[ClaimPhotos]", sql, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("[exchanges].[Messages]", sql, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("[Wanted]", sql, StringComparison.OrdinalIgnoreCase);
    }

    private static void AssertSingleRowQuestionQuery(string sql)
    {
        Assert.Contains("[exchanges].[ClaimQuestions]", sql, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("[MemberId]", sql, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("[ClaimId]", sql, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("[Id]", sql, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("[Text]", sql, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("[exchanges].[ClaimStatements]", sql, StringComparison.OrdinalIgnoreCase);
    }

    private static void AssertNoStatementSelect(IReadOnlyList<string> commands) =>
        Assert.DoesNotContain(
            commands,
            command => command.Contains("SELECT", StringComparison.OrdinalIgnoreCase) &&
                       command.Contains("[exchanges].[ClaimStatements]", StringComparison.OrdinalIgnoreCase));

    private sealed class SqlCaptureInterceptor : DbCommandInterceptor
    {
        private readonly ConcurrentQueue<string> _commands = new();
        private IHttpContextAccessor? _httpContextAccessor;

        public void Attach(IHttpContextAccessor httpContextAccessor) => _httpContextAccessor = httpContextAccessor;

        public void Reset()
        {
            while (_commands.TryDequeue(out _)) { }
        }

        public IReadOnlyList<string> Snapshot() => [.. _commands];

        private void Record(DbCommand command)
        {
            if (_httpContextAccessor?.HttpContext is not null)
                _commands.Enqueue(command.CommandText);
        }

        public override ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(
            DbCommand command, CommandEventData eventData, InterceptionResult<DbDataReader> result,
            CancellationToken cancellationToken = default)
        {
            Record(command);
            return new ValueTask<InterceptionResult<DbDataReader>>(result);
        }

        public override ValueTask<InterceptionResult<object>> ScalarExecutingAsync(
            DbCommand command, CommandEventData eventData, InterceptionResult<object> result,
            CancellationToken cancellationToken = default)
        {
            Record(command);
            return new ValueTask<InterceptionResult<object>>(result);
        }

        public override ValueTask<InterceptionResult<int>> NonQueryExecutingAsync(
            DbCommand command, CommandEventData eventData, InterceptionResult<int> result,
            CancellationToken cancellationToken = default)
        {
            Record(command);
            return new ValueTask<InterceptionResult<int>>(result);
        }
    }
}
