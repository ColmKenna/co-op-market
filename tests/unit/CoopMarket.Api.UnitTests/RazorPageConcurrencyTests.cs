using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net;
using System.Security.Claims;
using System.Text;
using CoopMarket.Web.Pages;
using CoopMarket.Web.Pages.Members;
using CoopMarket.Web.Services;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.ModelBinding;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.AspNetCore.Mvc.ViewFeatures;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Configuration;
using Xunit.Abstractions;
using ListingDetailsModel = CoopMarket.Web.Pages.Listings.DetailsModel;
using NewRequestModel = CoopMarket.Web.Pages.Requests.NewModel;
using RequestDetailsModel = CoopMarket.Web.Pages.Requests.DetailsModel;

namespace CoopMarket.Api.UnitTests;

public sealed class RazorPageConcurrencyTests(ITestOutputHelper output)
{
    private static readonly Guid MemberId = Guid.Parse("11111111-1111-1111-1111-111111111111");
    private static readonly Guid ListingId = Guid.Parse("22222222-2222-2222-2222-222222222222");
    private static readonly Guid RequestId = Guid.Parse("33333333-3333-3333-3333-333333333333");
    private static readonly Guid AlertId = Guid.Parse("44444444-4444-4444-4444-444444444444");

    private static readonly string OtherMemberJson =
        $$"""{"id":"{{MemberId}}","displayName":"Bri","joinedAtUtc":"2026-01-01T00:00:00Z","area":"Cork","isYou":false,"distanceKm":null}""";

    private static readonly string OwnMemberJson =
        $$"""{"id":"{{MemberId}}","displayName":"Ally","joinedAtUtc":"2026-01-01T00:00:00Z","area":"Cork","isYou":true,"distanceKm":null}""";

    private static readonly string AvailableListingJson =
        $$"""{"id":"{{ListingId}}","kind":"Item","title":"Drill","description":"Cordless","quantity":null,"useBy":null,"area":"Cork","isAvailable":true,"hasExpired":false,"publishedAtUtc":"2026-01-01T00:00:00Z","photoIds":[],"memberId":"{{MemberId}}","memberName":"Bri","isYours":false,"distanceKm":null}""";

    private static readonly string UnavailableListingJson =
        $$"""{"id":"{{ListingId}}","kind":"Item","title":"Drill","description":"Cordless","quantity":null,"useBy":null,"area":"Cork","isAvailable":false,"hasExpired":false,"publishedAtUtc":"2026-01-01T00:00:00Z","photoIds":[],"memberId":"{{MemberId}}","memberName":"Bri","isYours":false,"distanceKm":null}""";

    private static readonly string AcceptedRequestJson =
        $$"""{"id":"{{RequestId}}","listingId":"{{ListingId}}","listingKind":"Item","listingTitle":"Drill","purpose":"Shelf","timing":"Today","status":"Accepted","createdAtUtc":"2026-01-01T00:00:00Z","expiresAtUtc":"2026-01-08T00:00:00Z","isYours":true,"canExtend":false,"memberId":"{{MemberId}}","memberName":"Bri","distanceKm":null}""";

    private static readonly string OpenRequestJson =
        $$"""{"id":"{{RequestId}}","listingId":"{{ListingId}}","listingKind":"Item","listingTitle":"Drill","purpose":"Shelf","timing":"Today","status":"Open","createdAtUtc":"2026-01-01T00:00:00Z","expiresAtUtc":"2026-01-08T00:00:00Z","isYours":true,"canExtend":false,"memberId":"{{MemberId}}","memberName":"Bri","distanceKm":null}""";

    private static readonly string ExchangeJson =
        """{"status":"Arranging","agreed":null,"agreedAtUtc":null,"proposed":{"id":"55555555-5555-5555-5555-555555555555","isYours":false,"inReturn":"Jam","returnBy":"2026-06-01"},"closedByYou":null,"closedAtUtc":null,"closeReason":null,"messages":[]}""";

    private static readonly string ReviewsJson = """{"summary":null,"reviews":[],"hasMore":false}""";
    private static readonly string RatingsJson = """{"summary":null,"ratings":[],"hasMore":false}""";
    private static readonly string AreaPromptTrueJson = """{"show":true}""";
    private static readonly string OwnVerificationJson = """{"summary":null,"area":"Cork","latest":null}""";
    private static readonly string NoSuspensionJson = """{"current":null}""";
    private static readonly string ActiveSuspensionJson = """{"current":{"reason":"Policy","startedAtUtc":"2026-01-01T00:00:00Z","contactEmail":"help@coop.test"}}""";
    private static readonly string OverdueLoanJson = $$"""[{"id":"{{RequestId}}","listingTitle":"Saw","memberName":"Caz","dueOn":"2026-01-01","isOverdue":true}]""";
    private static readonly string OpenOwnRequestSummaryJson = $$"""[{"id":"{{RequestId}}","listingId":"{{ListingId}}","listingTitle":"Drill","status":"Open","isYours":true,"memberName":"Bri"}]""";
    private static readonly string UnseenAlertsJson = $$"""{"urgent":[],"alerts":[{"id":"{{AlertId}}","kind":"RequestReceived","subjectId":"{{RequestId}}","title":"Drill","actorName":"Bri","createdAtUtc":"2026-01-01T00:00:00Z","isSeen":false}],"hasMore":false}""";
    private static readonly string SeenAlertsJson = $$"""{"urgent":[],"alerts":[{"id":"{{AlertId}}","kind":"RequestReceived","subjectId":"{{RequestId}}","title":"Drill","actorName":"Bri","createdAtUtc":"2026-01-01T00:00:00Z","isSeen":true}],"hasMore":false}""";
    private static readonly string AccountJson = """{"roles":["SysAdmin"]}""";

    [Fact]
    public async Task Should_OverlapFollowUpCalls_When_ProfileLoadsOtherMember()
    {
        using var handler = new DelayedStubHandler(TimeSpan.FromMilliseconds(60), request => request.RequestUri!.AbsolutePath switch
        {
            var path when path == $"/api/v1/members/{MemberId}" => JsonResponse(OtherMemberJson),
            "/api/v1/listings" => JsonResponse("""{"listings":[],"hasMore":false}"""),
            "/api/v1/projects" => JsonResponse("""{"projects":[],"hasMore":false}"""),
            var path when path == $"/api/v1/members/{MemberId}/reviews" => JsonResponse(ReviewsJson),
            var path when path == $"/api/v1/members/{MemberId}/buyer-ratings" => JsonResponse(RatingsJson),
            "/api/v1/members/me/area-prompt" => JsonResponse(AreaPromptTrueJson),
            _ => throw new InvalidOperationException($"Unexpected path: {request.RequestUri}")
        });
        var model = AttachContext(CreateProfileModel(handler));
        model.PageNumber = 9999;

        var sw = Stopwatch.StartNew();
        await model.OnGetAsync(MemberId, CancellationToken.None);
        sw.Stop();
        output.WriteLine($"Profile (other member): {sw.ElapsedMilliseconds} ms, max in-flight: {handler.MaxInFlight}");

        Assert.Equal(1000, model.PageNumber);
        Assert.True(model.AskForLocation);
        Assert.False(model.ListingsFailed);
        Assert.NotNull(model.Reviews);
        Assert.True(handler.MaxInFlight >= 3, $"Expected >= 3 concurrent follow-up calls, observed {handler.MaxInFlight}.");
        Assert.True(handler.CompletedBefore($"/api/v1/members/{MemberId}", "/api/v1/listings"));
        Assert.True(handler.CompletedBefore($"/api/v1/members/{MemberId}", $"/api/v1/members/{MemberId}/reviews"));
        Assert.True(handler.CompletedBefore($"/api/v1/members/{MemberId}", "/api/v1/members/me/area-prompt"));
    }

    [Fact]
    public async Task Should_OverlapFollowUpCallsAndSkipAreaPrompt_When_ProfileLoadsOwnMember()
    {
        using var handler = new DelayedStubHandler(TimeSpan.FromMilliseconds(60), request => request.RequestUri!.AbsolutePath switch
        {
            var path when path == $"/api/v1/members/{MemberId}" => JsonResponse(OwnMemberJson),
            "/api/v1/listings" => JsonResponse("""{"listings":[],"hasMore":false}"""),
            "/api/v1/projects" => JsonResponse("""{"projects":[],"hasMore":false}"""),
            var path when path == $"/api/v1/members/{MemberId}/reviews" => JsonResponse(ReviewsJson),
            var path when path == $"/api/v1/members/{MemberId}/buyer-ratings" => JsonResponse(RatingsJson),
            "/api/v1/members/me/verifications" => JsonResponse(OwnVerificationJson),
            "/api/v1/commerce/me" => JsonResponse("""{"roles":[],"defaultRole":null,"needsBusinessProfile":false,"business":null}"""),
            _ => throw new InvalidOperationException($"Unexpected path: {request.RequestUri}")
        });
        var model = AttachContext(CreateProfileModel(handler));

        await model.OnGetAsync(MemberId, CancellationToken.None);

        Assert.False(model.AskForLocation);
        Assert.NotNull(model.OwnVerification);
        Assert.NotNull(model.Commerce);
        Assert.DoesNotContain("/api/v1/members/me/area-prompt", handler.Paths);
        Assert.True(handler.MaxInFlight >= 4, $"Expected >= 4 concurrent follow-up calls, observed {handler.MaxInFlight}.");
    }

    [Fact]
    public async Task Should_PreservePartialFailureAndStatusCodes_When_ProfileCallsFail()
    {
        using var listingsFailHandler = new DelayedStubHandler(TimeSpan.Zero, request => request.RequestUri!.AbsolutePath switch
        {
            var path when path == $"/api/v1/members/{MemberId}" => JsonResponse(OtherMemberJson),
            "/api/v1/listings" => new HttpResponseMessage(HttpStatusCode.ServiceUnavailable),
            "/api/v1/projects" => new HttpResponseMessage(HttpStatusCode.ServiceUnavailable),
            var path when path == $"/api/v1/members/{MemberId}/reviews" => new HttpResponseMessage(HttpStatusCode.ServiceUnavailable),
            var path when path == $"/api/v1/members/{MemberId}/buyer-ratings" => new HttpResponseMessage(HttpStatusCode.ServiceUnavailable),
            "/api/v1/members/me/area-prompt" => JsonResponse(AreaPromptTrueJson),
            _ => throw new InvalidOperationException($"Unexpected path: {request.RequestUri}")
        });
        var partialModel = AttachContext(CreateProfileModel(listingsFailHandler));
        await partialModel.OnGetAsync(MemberId, CancellationToken.None);
        Assert.False(partialModel.ApiFailed);
        Assert.True(partialModel.ListingsFailed);
        Assert.Empty(partialModel.Listings);
        Assert.Null(partialModel.Reviews);
        Assert.Null(partialModel.BuyerRatings);
        Assert.True(partialModel.AskForLocation);

        using var notFoundHandler = new DelayedStubHandler(TimeSpan.Zero, _ => new HttpResponseMessage(HttpStatusCode.NotFound));
        var notFoundModel = AttachContext(CreateProfileModel(notFoundHandler));
        await notFoundModel.OnGetAsync(MemberId, CancellationToken.None);
        Assert.False(notFoundModel.ApiFailed);
        Assert.Equal(StatusCodes.Status404NotFound, notFoundModel.Response.StatusCode);
        Assert.Single(notFoundHandler.Paths);

        using var unavailableHandler = new DelayedStubHandler(TimeSpan.Zero, _ => new HttpResponseMessage(HttpStatusCode.ServiceUnavailable));
        var unavailableModel = AttachContext(CreateProfileModel(unavailableHandler));
        await unavailableModel.OnGetAsync(MemberId, CancellationToken.None);
        Assert.True(unavailableModel.ApiFailed);
        Assert.Equal(StatusCodes.Status503ServiceUnavailable, unavailableModel.Response.StatusCode);
    }

    [Fact]
    public async Task Should_PropagateCancellation_When_ProfileFollowUpCancelled()
    {
        using var cts = new CancellationTokenSource();
        using var handler = new DelayedStubHandler(TimeSpan.Zero, request =>
        {
            if (request.RequestUri!.AbsolutePath == $"/api/v1/members/{MemberId}")
                return JsonResponse(OtherMemberJson);
            cts.Cancel();
            throw new OperationCanceledException(cts.Token);
        });
        var model = AttachContext(CreateProfileModel(handler));

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => model.OnGetAsync(MemberId, cts.Token));
    }

    [Fact]
    public async Task Should_OverlapFollowUpCalls_When_ListingDetailsLoadsForSignedInNonOwner()
    {
        using var handler = new DelayedStubHandler(TimeSpan.FromMilliseconds(60), request => request.RequestUri!.AbsolutePath switch
        {
            var path when path == $"/api/v1/listings/{ListingId}" => JsonResponse(AvailableListingJson),
            "/api/v1/members/me/suspension" => JsonResponse(NoSuspensionJson),
            "/api/v1/requests" => JsonResponse("[]"),
            "/api/v1/loans" => JsonResponse("[]"),
            "/api/v1/members/me/area-prompt" => JsonResponse(AreaPromptTrueJson),
            _ => throw new InvalidOperationException($"Unexpected path: {request.RequestUri}")
        });
        CoopMarketApiClient apiClient = CreateApiClient(handler);
        var model = AttachContext(
            new ListingDetailsModel(apiClient, CreateMemberStanding(apiClient), EmptyConfig()),
            nickname: "Ally");

        var sw = Stopwatch.StartNew();
        await model.OnGetAsync(ListingId, CancellationToken.None);
        sw.Stop();
        output.WriteLine($"Listings/Details: {sw.ElapsedMilliseconds} ms, max in-flight: {handler.MaxInFlight}");

        Assert.True(model.CanAsk);
        Assert.False(model.ApiFailed);
        Assert.True(model.AskForLocation);
        Assert.True(handler.MaxInFlight >= 4, $"Expected >= 4 concurrent follow-up calls, observed {handler.MaxInFlight}.");
        Assert.True(handler.CompletedBefore($"/api/v1/listings/{ListingId}", "/api/v1/requests"));
        Assert.True(handler.CompletedBefore($"/api/v1/listings/{ListingId}", "/api/v1/loans"));
        Assert.True(handler.CompletedBefore($"/api/v1/listings/{ListingId}", "/api/v1/members/me/area-prompt"));
    }

    [Fact]
    public async Task Should_IgnoreLoansResult_When_CanAskIsFalseFromRequestsOrSuspension()
    {
        using var openRequestHandler = new DelayedStubHandler(TimeSpan.Zero, request => request.RequestUri!.AbsolutePath switch
        {
            var path when path == $"/api/v1/listings/{ListingId}" => JsonResponse(AvailableListingJson),
            "/api/v1/members/me/suspension" => JsonResponse(NoSuspensionJson),
            "/api/v1/requests" => JsonResponse(OpenOwnRequestSummaryJson),
            "/api/v1/loans" => new HttpResponseMessage(HttpStatusCode.ServiceUnavailable),
            "/api/v1/members/me/area-prompt" => JsonResponse(AreaPromptTrueJson),
            _ => throw new InvalidOperationException($"Unexpected path: {request.RequestUri}")
        });
        CoopMarketApiClient openApi = CreateApiClient(openRequestHandler);
        var openModel = AttachContext(
            new ListingDetailsModel(openApi, CreateMemberStanding(openApi), EmptyConfig()),
            nickname: "Ally");

        await openModel.OnGetAsync(ListingId, CancellationToken.None);

        Assert.False(openModel.CanAsk);
        Assert.False(openModel.ApiFailed);
        Assert.Empty(openModel.Loans);
        Assert.True(openModel.AskForLocation);

        using var suspendedHandler = new DelayedStubHandler(TimeSpan.Zero, request => request.RequestUri!.AbsolutePath switch
        {
            var path when path == $"/api/v1/listings/{ListingId}" => JsonResponse(AvailableListingJson),
            "/api/v1/members/me/suspension" => JsonResponse(ActiveSuspensionJson),
            "/api/v1/requests" => JsonResponse("[]"),
            "/api/v1/loans" => new HttpResponseMessage(HttpStatusCode.ServiceUnavailable),
            "/api/v1/members/me/area-prompt" => JsonResponse(AreaPromptTrueJson),
            _ => throw new InvalidOperationException($"Unexpected path: {request.RequestUri}")
        });
        CoopMarketApiClient suspendedApi = CreateApiClient(suspendedHandler);
        var suspendedModel = AttachContext(
            new ListingDetailsModel(suspendedApi, CreateMemberStanding(suspendedApi), EmptyConfig()),
            nickname: "Ally");

        await suspendedModel.OnGetAsync(ListingId, CancellationToken.None);

        Assert.True(suspendedModel.IsSuspended);
        Assert.False(suspendedModel.CanAsk);
        Assert.False(suspendedModel.ApiFailed);
        Assert.Empty(suspendedModel.Loans);
    }

    [Fact]
    public async Task Should_SkipLoansWhenUnavailableAndDisableCanAskWhenOverdue_On_ListingDetails()
    {
        using var unavailableHandler = new DelayedStubHandler(TimeSpan.Zero, request => request.RequestUri!.AbsolutePath switch
        {
            var path when path == $"/api/v1/listings/{ListingId}" => JsonResponse(UnavailableListingJson),
            "/api/v1/members/me/suspension" => JsonResponse(NoSuspensionJson),
            "/api/v1/requests" => JsonResponse("[]"),
            "/api/v1/members/me/area-prompt" => JsonResponse(AreaPromptTrueJson),
            _ => throw new InvalidOperationException($"Unexpected path: {request.RequestUri}")
        });
        CoopMarketApiClient unavailableApi = CreateApiClient(unavailableHandler);
        var unavailableModel = AttachContext(
            new ListingDetailsModel(unavailableApi, CreateMemberStanding(unavailableApi), EmptyConfig()),
            nickname: "Ally");

        await unavailableModel.OnGetAsync(ListingId, CancellationToken.None);

        Assert.False(unavailableModel.CanAsk);
        Assert.DoesNotContain("/api/v1/loans", unavailableHandler.Paths);

        using var overdueHandler = new DelayedStubHandler(TimeSpan.Zero, request => request.RequestUri!.AbsolutePath switch
        {
            var path when path == $"/api/v1/listings/{ListingId}" => JsonResponse(AvailableListingJson),
            "/api/v1/members/me/suspension" => JsonResponse(NoSuspensionJson),
            "/api/v1/requests" => JsonResponse("[]"),
            "/api/v1/loans" => JsonResponse(OverdueLoanJson),
            "/api/v1/members/me/area-prompt" => JsonResponse("""{"show":false}"""),
            _ => throw new InvalidOperationException($"Unexpected path: {request.RequestUri}")
        });
        CoopMarketApiClient overdueApi = CreateApiClient(overdueHandler);
        var overdueModel = AttachContext(
            new ListingDetailsModel(overdueApi, CreateMemberStanding(overdueApi), EmptyConfig()),
            nickname: "Ally");

        await overdueModel.OnGetAsync(ListingId, CancellationToken.None);

        Assert.False(overdueModel.CanAsk);
        Assert.Single(overdueModel.Loans);
        Assert.False(overdueModel.ApiFailed);
    }

    [Fact]
    public async Task Should_PropagateCancellation_When_ListingDetailsFollowUpCancelled()
    {
        using var cts = new CancellationTokenSource();
        using var handler = new DelayedStubHandler(TimeSpan.Zero, request =>
        {
            if (request.RequestUri!.AbsolutePath == $"/api/v1/listings/{ListingId}")
                return JsonResponse(AvailableListingJson);
            cts.Cancel();
            throw new OperationCanceledException(cts.Token);
        });
        CoopMarketApiClient apiClient = CreateApiClient(handler);
        var model = AttachContext(
            new ListingDetailsModel(apiClient, CreateMemberStanding(apiClient), EmptyConfig()),
            nickname: "Ally",
            requestAborted: cts.Token);

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => model.OnGetAsync(ListingId, cts.Token));
    }

    [Fact]
    public async Task Should_OverlapAlertsMarkSeenWithRequestsAndAccount_When_ActivityLoadsWithUnseenAlerts()
    {
        using var handler = new DelayedStubHandler(
            path => path switch
            {
                "/api/v1/requests" => TimeSpan.FromMilliseconds(140),
                _ => TimeSpan.FromMilliseconds(50)
            },
            request => request.RequestUri!.AbsolutePath switch
            {
                "/api/v1/members/me" => JsonResponse(OwnMemberJson),
                "/api/v1/alerts" => JsonResponse(UnseenAlertsJson),
                "/api/v1/alerts/seen" => new HttpResponseMessage(HttpStatusCode.NoContent),
                "/api/v1/requests" => JsonResponse("[]"),
                "/api/v1/listings/interests" => JsonResponse("[]"),
                "/api/v1/me" => JsonResponse(AccountJson),
                "/api/v1/moderation/refunds" => JsonResponse("""{"refunds":[],"hasMore":false}"""),
                _ => throw new InvalidOperationException($"Unexpected path: {request.RequestUri}")
            });
        using var cache = new MemoryCache(new MemoryCacheOptions());
        CoopMarketApiClient client = CreateApiClient(handler);
        var model = AttachContext(
            new ActivityModel(client, new UnseenAlerts(client, cache, TimeProvider.System), new MemberRequests(client)),
            nickname: "Ally");

        var sw = Stopwatch.StartNew();
        IActionResult result = await model.OnGetAsync(CancellationToken.None);
        sw.Stop();
        output.WriteLine($"Activity (unseen alerts): {sw.ElapsedMilliseconds} ms, max in-flight: {handler.MaxInFlight}");

        Assert.IsType<PageResult>(result);
        Assert.False(model.ApiFailed);
        Assert.True(model.CanModerate);
        Assert.True(model.IsAdministrator);
        Assert.True(handler.MaxInFlight >= 3, $"Expected >= 3 concurrent calls after EnsureOwnProfileAsync, observed {handler.MaxInFlight}.");
        Assert.True(handler.CompletedBefore("/api/v1/members/me", "/api/v1/alerts"));
        Assert.True(handler.CompletedBefore("/api/v1/members/me", "/api/v1/requests"));
        Assert.True(handler.CompletedBefore("/api/v1/members/me", "/api/v1/me"));
        Assert.True(handler.CompletedBefore("/api/v1/alerts", "/api/v1/alerts/seen"));
        Assert.True(
            handler.Overlapped("/api/v1/alerts/seen", "/api/v1/requests"),
            "Expected MarkAlertsSeenAsync to overlap in flight with GetRequestsAsync.");
    }

    [Fact]
    public async Task Should_PreservePartialFailureAndSkipMarkSeen_When_ActivityAlertsSeenOrFailed()
    {
        using var seenHandler = new DelayedStubHandler(TimeSpan.Zero, request => request.RequestUri!.AbsolutePath switch
        {
            "/api/v1/members/me" => JsonResponse(OwnMemberJson),
            "/api/v1/alerts" => JsonResponse(SeenAlertsJson),
            "/api/v1/requests" => new HttpResponseMessage(HttpStatusCode.ServiceUnavailable),
            "/api/v1/listings/interests" => new HttpResponseMessage(HttpStatusCode.ServiceUnavailable),
            "/api/v1/me" => new HttpResponseMessage(HttpStatusCode.ServiceUnavailable),
            _ => throw new InvalidOperationException($"Unexpected path: {request.RequestUri}")
        });
        using var cache = new MemoryCache(new MemoryCacheOptions());
        CoopMarketApiClient client = CreateApiClient(seenHandler);
        var model = AttachContext(
            new ActivityModel(client, new UnseenAlerts(client, cache, TimeProvider.System), new MemberRequests(client)),
            nickname: "Ally");

        await model.OnGetAsync(CancellationToken.None);

        Assert.True(model.ApiFailed);
        Assert.Empty(model.Requests);
        Assert.False(model.CanModerate);
        Assert.False(model.IsAdministrator);
        Assert.DoesNotContain("/api/v1/alerts/seen", seenHandler.Paths);
    }

    [Fact]
    public async Task Should_PropagateCancellation_When_ActivityFollowUpCancelled()
    {
        using var cts = new CancellationTokenSource();
        using var handler = new DelayedStubHandler(TimeSpan.Zero, request =>
        {
            if (request.RequestUri!.AbsolutePath == "/api/v1/members/me")
                return JsonResponse(OwnMemberJson);
            cts.Cancel();
            throw new OperationCanceledException(cts.Token);
        });
        using var cache = new MemoryCache(new MemoryCacheOptions());
        CoopMarketApiClient client = CreateApiClient(handler);
        var model = AttachContext(
            new ActivityModel(client, new UnseenAlerts(client, cache, TimeProvider.System), new MemberRequests(client)),
            nickname: "Ally");

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => model.OnGetAsync(cts.Token));
    }

    [Fact]
    public async Task Should_OverlapFollowUpCalls_When_RequestDetailsLoadsAcceptedRequest()
    {
        using var handler = new DelayedStubHandler(TimeSpan.FromMilliseconds(60), request => request.RequestUri!.AbsolutePath switch
        {
            var path when path == $"/api/v1/requests/{RequestId}" => JsonResponse(AcceptedRequestJson),
            "/api/v1/members/me/suspension" => JsonResponse(NoSuspensionJson),
            var path when path == $"/api/v1/exchanges/{RequestId}" => JsonResponse(ExchangeJson),
            "/api/v1/members/me/area-prompt" => JsonResponse(AreaPromptTrueJson),
            _ => throw new InvalidOperationException($"Unexpected path: {request.RequestUri}")
        });
        CoopMarketApiClient apiClient = CreateApiClient(handler);
        var model = AttachContext(new RequestDetailsModel(apiClient, CreateMemberStanding(apiClient), TimeProvider.System), nickname: "Ally");

        var sw = Stopwatch.StartNew();
        IActionResult result = await model.OnGetAsync(RequestId, CancellationToken.None);
        sw.Stop();
        output.WriteLine($"Requests/Details (accepted): {sw.ElapsedMilliseconds} ms, max in-flight: {handler.MaxInFlight}");

        Assert.IsType<PageResult>(result);
        Assert.False(model.ApiFailed);
        Assert.NotNull(model.Exchange);
        Assert.Equal("Jam", model.InReturn);
        Assert.Equal("2026-06-01", model.ReturnBy);
        Assert.True(model.AskForLocation);
        Assert.True(handler.MaxInFlight >= 3, $"Expected >= 3 concurrent follow-up calls, observed {handler.MaxInFlight}.");
        Assert.True(handler.CompletedBefore($"/api/v1/requests/{RequestId}", $"/api/v1/exchanges/{RequestId}"));
        Assert.True(handler.CompletedBefore($"/api/v1/requests/{RequestId}", "/api/v1/members/me/area-prompt"));
    }

    [Fact]
    public async Task Should_PreserveRedirectsPartialFailureAndSkipExchange_On_RequestDetails()
    {
        using var forbiddenHandler = new DelayedStubHandler(TimeSpan.Zero, _ => new HttpResponseMessage(HttpStatusCode.Forbidden));
        CoopMarketApiClient forbiddenApi = CreateApiClient(forbiddenHandler);
        var forbiddenModel = AttachContext(new RequestDetailsModel(forbiddenApi, CreateMemberStanding(forbiddenApi), TimeProvider.System), nickname: "Ally");
        var redirect = Assert.IsType<RedirectToPageResult>(await forbiddenModel.OnGetAsync(RequestId, CancellationToken.None));
        Assert.Equal("/Account/AccessDenied", redirect.PageName);
        Assert.Single(forbiddenHandler.Paths);

        using var openHandler = new DelayedStubHandler(TimeSpan.Zero, request => request.RequestUri!.AbsolutePath switch
        {
            var path when path == $"/api/v1/requests/{RequestId}" => JsonResponse(OpenRequestJson),
            "/api/v1/members/me/suspension" => JsonResponse(NoSuspensionJson),
            "/api/v1/members/me/area-prompt" => JsonResponse(AreaPromptTrueJson),
            _ => throw new InvalidOperationException($"Unexpected path: {request.RequestUri}")
        });
        CoopMarketApiClient openApi = CreateApiClient(openHandler);
        var openModel = AttachContext(new RequestDetailsModel(openApi, CreateMemberStanding(openApi), TimeProvider.System), nickname: "Ally");
        await openModel.OnGetAsync(RequestId, CancellationToken.None);
        Assert.DoesNotContain($"/api/v1/exchanges/{RequestId}", openHandler.Paths);
        Assert.True(openModel.AskForLocation);

        using var exchangeFailHandler = new DelayedStubHandler(TimeSpan.Zero, request => request.RequestUri!.AbsolutePath switch
        {
            var path when path == $"/api/v1/requests/{RequestId}" => JsonResponse(AcceptedRequestJson),
            "/api/v1/members/me/suspension" => JsonResponse(NoSuspensionJson),
            var path when path == $"/api/v1/exchanges/{RequestId}" => new HttpResponseMessage(HttpStatusCode.ServiceUnavailable),
            "/api/v1/members/me/area-prompt" => JsonResponse(AreaPromptTrueJson),
            _ => throw new InvalidOperationException($"Unexpected path: {request.RequestUri}")
        });
        CoopMarketApiClient exchangeFailApi = CreateApiClient(exchangeFailHandler);
        var exchangeFailModel = AttachContext(new RequestDetailsModel(exchangeFailApi, CreateMemberStanding(exchangeFailApi), TimeProvider.System), nickname: "Ally");
        await exchangeFailModel.OnGetAsync(RequestId, CancellationToken.None);
        Assert.True(exchangeFailModel.ApiFailed);
        Assert.Null(exchangeFailModel.Exchange);
        Assert.True(exchangeFailModel.AskForLocation);
    }

    [Fact]
    public async Task Should_PropagateCancellation_When_RequestDetailsFollowUpCancelled()
    {
        using var cts = new CancellationTokenSource();
        using var handler = new DelayedStubHandler(TimeSpan.Zero, request =>
        {
            if (request.RequestUri!.AbsolutePath == $"/api/v1/requests/{RequestId}")
                return JsonResponse(AcceptedRequestJson);
            cts.Cancel();
            throw new OperationCanceledException(cts.Token);
        });
        CoopMarketApiClient apiClient = CreateApiClient(handler);
        var model = AttachContext(
            new RequestDetailsModel(apiClient, CreateMemberStanding(apiClient), TimeProvider.System),
            nickname: "Ally",
            requestAborted: cts.Token);

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => model.OnGetAsync(RequestId, cts.Token));
    }

    [Fact]
    public async Task Should_OverlapListingAndLoans_When_NewRequestLoadsOnGet()
    {
        using var handler = new DelayedStubHandler(TimeSpan.FromMilliseconds(60), request => request.RequestUri!.AbsolutePath switch
        {
            "/api/v1/members/me" => JsonResponse(OwnMemberJson),
            var path when path == $"/api/v1/listings/{ListingId}" => JsonResponse(AvailableListingJson),
            "/api/v1/loans" => JsonResponse("[]"),
            _ => throw new InvalidOperationException($"Unexpected path: {request.RequestUri}")
        });
        var model = AttachContext(new NewRequestModel(CreateApiClient(handler)), nickname: "Ally");
        model.ListingId = ListingId;

        var sw = Stopwatch.StartNew();
        IActionResult result = await model.OnGetAsync(CancellationToken.None);
        sw.Stop();
        output.WriteLine($"Requests/New (GET): {sw.ElapsedMilliseconds} ms, max in-flight: {handler.MaxInFlight}");

        Assert.IsType<PageResult>(result);
        Assert.False(model.ApiFailed);
        Assert.NotNull(model.Listing);
        Assert.True(handler.MaxInFlight >= 2, $"Expected >= 2 concurrent calls in LoadAsync, observed {handler.MaxInFlight}.");
        Assert.True(handler.CompletedBefore("/api/v1/members/me", $"/api/v1/listings/{ListingId}"));
        Assert.True(handler.CompletedBefore("/api/v1/members/me", "/api/v1/loans"));
    }

    [Fact]
    public async Task Should_OverlapListingAndLoans_When_NewRequestReloadsAfterFailedPost()
    {
        using var handler = new DelayedStubHandler(TimeSpan.FromMilliseconds(60), request => request.RequestUri!.AbsolutePath switch
        {
            var path when path == $"/api/v1/requests/{RequestId}" =>
                new HttpResponseMessage(HttpStatusCode.BadRequest)
                {
                    Content = new StringContent("""{"errors":{"purpose":["Too short"]}}""", Encoding.UTF8, "application/json")
                },
            var path when path == $"/api/v1/listings/{ListingId}" => JsonResponse(AvailableListingJson),
            "/api/v1/loans" => JsonResponse(OverdueLoanJson),
            _ => throw new InvalidOperationException($"Unexpected path: {request.RequestUri}")
        });
        var model = AttachContext(new NewRequestModel(CreateApiClient(handler)), nickname: "Ally");
        model.Id = RequestId;
        model.ListingId = ListingId;

        var sw = Stopwatch.StartNew();
        IActionResult result = await model.OnPostAsync(CancellationToken.None);
        sw.Stop();
        output.WriteLine($"Requests/New (failed POST): {sw.ElapsedMilliseconds} ms, max in-flight: {handler.MaxInFlight}");

        Assert.IsType<PageResult>(result);
        Assert.False(model.ApiFailed);
        Assert.True(model.HasOverdue);
        Assert.True(model.ModelState.ContainsKey("purpose"));
        Assert.True(handler.MaxInFlight >= 2, $"Expected >= 2 concurrent calls in LoadAsync, observed {handler.MaxInFlight}.");
        Assert.True(handler.CompletedBefore($"/api/v1/requests/{RequestId}", $"/api/v1/listings/{ListingId}"));
        Assert.True(handler.CompletedBefore($"/api/v1/requests/{RequestId}", "/api/v1/loans"));
    }

    [Fact]
    public async Task Should_PreserveApiFailedForbiddenAndCancellation_On_NewRequest()
    {
        using var notFoundListingHandler = new DelayedStubHandler(TimeSpan.Zero, request => request.RequestUri!.AbsolutePath switch
        {
            "/api/v1/members/me" => JsonResponse(OwnMemberJson),
            var path when path == $"/api/v1/listings/{ListingId}" => new HttpResponseMessage(HttpStatusCode.NotFound),
            "/api/v1/loans" => JsonResponse("[]"),
            _ => throw new InvalidOperationException($"Unexpected path: {request.RequestUri}")
        });
        var notFoundModel = AttachContext(new NewRequestModel(CreateApiClient(notFoundListingHandler)), nickname: "Ally");
        notFoundModel.ListingId = ListingId;
        await notFoundModel.OnGetAsync(CancellationToken.None);
        Assert.Null(notFoundModel.Listing);
        Assert.False(notFoundModel.ApiFailed);

        using var loansFailHandler = new DelayedStubHandler(TimeSpan.Zero, request => request.RequestUri!.AbsolutePath switch
        {
            "/api/v1/members/me" => JsonResponse(OwnMemberJson),
            var path when path == $"/api/v1/listings/{ListingId}" => JsonResponse(AvailableListingJson),
            "/api/v1/loans" => new HttpResponseMessage(HttpStatusCode.ServiceUnavailable),
            _ => throw new InvalidOperationException($"Unexpected path: {request.RequestUri}")
        });
        var loansFailModel = AttachContext(new NewRequestModel(CreateApiClient(loansFailHandler)), nickname: "Ally");
        loansFailModel.ListingId = ListingId;
        await loansFailModel.OnGetAsync(CancellationToken.None);
        Assert.True(loansFailModel.ApiFailed);

        using var forbiddenHandler = new DelayedStubHandler(TimeSpan.Zero, _ => new HttpResponseMessage(HttpStatusCode.Forbidden));
        var forbiddenModel = AttachContext(new NewRequestModel(CreateApiClient(forbiddenHandler)), nickname: "Ally");
        forbiddenModel.Id = RequestId;
        forbiddenModel.ListingId = ListingId;
        var redirect = Assert.IsType<RedirectToPageResult>(await forbiddenModel.OnPostAsync(CancellationToken.None));
        Assert.Equal("/Account/AccessDenied", redirect.PageName);
        Assert.Single(forbiddenHandler.Paths);

        using var cts = new CancellationTokenSource();
        using var cancelHandler = new DelayedStubHandler(TimeSpan.Zero, request =>
        {
            if (request.RequestUri!.AbsolutePath == "/api/v1/members/me")
                return JsonResponse(OwnMemberJson);
            cts.Cancel();
            throw new OperationCanceledException(cts.Token);
        });
        var cancelModel = AttachContext(new NewRequestModel(CreateApiClient(cancelHandler)), nickname: "Ally");
        cancelModel.ListingId = ListingId;
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => cancelModel.OnGetAsync(cts.Token));
    }

    private static CoopMarketApiClient CreateApiClient(HttpMessageHandler handler) =>
        new(new HttpClient(handler) { BaseAddress = new Uri("https://coopmarket.test") });

    private static MemberStanding CreateMemberStanding(CoopMarketApiClient apiClient) =>
        new(apiClient, new MemoryCache(new MemoryCacheOptions()), TimeProvider.System);

    private static ProfileModel CreateProfileModel(HttpMessageHandler handler)
    {
        CoopMarketApiClient apiClient = CreateApiClient(handler);
        return new ProfileModel(
            apiClient,
            new ActiveCommerceSession(apiClient, new RoleSessionCookie(new EphemeralDataProtectionProvider())),
            EmptyConfig());
    }

    private static IConfiguration EmptyConfig() => new ConfigurationBuilder().Build();

    private static HttpResponseMessage JsonResponse(string json) =>
        new(HttpStatusCode.OK) { Content = new StringContent(json, Encoding.UTF8, "application/json") };

    private static TModel AttachContext<TModel>(
        TModel model, string? nickname = null, CancellationToken requestAborted = default) where TModel : PageModel
    {
        var httpContext = new DefaultHttpContext { RequestAborted = requestAborted };
        if (nickname is not null)
            httpContext.User = new ClaimsPrincipal(new ClaimsIdentity([new Claim("nickname", nickname)], "Test"));

        var actionContext = new ActionContext(httpContext, new RouteData(), new PageActionDescriptor(), new ModelStateDictionary());
        model.PageContext = new PageContext(actionContext)
        {
            ViewData = new ViewDataDictionary(new EmptyModelMetadataProvider(), actionContext.ModelState)
        };
        return model;
    }

    private sealed class DelayedStubHandler(
        Func<string, TimeSpan> delayForPath,
        Func<HttpRequestMessage, HttpResponseMessage> respond) : HttpMessageHandler
    {
        private readonly ConcurrentQueue<string> _paths = new();
        private readonly ConcurrentDictionary<string, (long Start, long End)> _timings = new();
        private int _inFlight;
        private int _maxInFlight;

        public DelayedStubHandler(TimeSpan delay, Func<HttpRequestMessage, HttpResponseMessage> respond)
            : this(_ => delay, respond)
        {
        }

        public int MaxInFlight => Volatile.Read(ref _maxInFlight);
        public IReadOnlyCollection<string> Paths => _paths.ToArray();

        public bool CompletedBefore(string firstPath, string secondPath) =>
            _timings.TryGetValue(firstPath, out (long Start, long End) first) &&
            _timings.TryGetValue(secondPath, out (long Start, long End) second) &&
            first.End <= second.Start;

        public bool Overlapped(string firstPath, string secondPath) =>
            _timings.TryGetValue(firstPath, out (long Start, long End) first) &&
            _timings.TryGetValue(secondPath, out (long Start, long End) second) &&
            first.Start < second.End && second.Start < first.End;

        protected override async Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request, CancellationToken cancellationToken)
        {
            string path = request.RequestUri!.AbsolutePath;
            _paths.Enqueue(path);
            int current = Interlocked.Increment(ref _inFlight);
            UpdateMax(current);
            long start = Stopwatch.GetTimestamp();
            try
            {
                TimeSpan delay = delayForPath(path);
                if (delay > TimeSpan.Zero)
                    await Task.Delay(delay, cancellationToken);
                return respond(request);
            }
            finally
            {
                long end = Stopwatch.GetTimestamp();
                _timings[path] = (start, end);
                Interlocked.Decrement(ref _inFlight);
            }
        }

        private void UpdateMax(int current)
        {
            int observed = Volatile.Read(ref _maxInFlight);
            while (current > observed && Interlocked.CompareExchange(ref _maxInFlight, current, observed) != observed)
                observed = Volatile.Read(ref _maxInFlight);
        }
    }
}
