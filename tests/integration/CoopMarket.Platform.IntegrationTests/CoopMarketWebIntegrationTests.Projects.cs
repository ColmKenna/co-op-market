using System.Net;
using CoopMarket.Web;
using Microsoft.AspNetCore.Mvc.Testing;

namespace CoopMarket.Platform.IntegrationTests;

public sealed partial class CoopMarketWebIntegrationTests
{
    private const string ProjectId = "22222222-2222-2222-2222-222222222222";
    private const string ProjectPath = "/projects/" + ProjectId;
    private const string OpenProjectJson = $$"""
        {"id":"{{ProjectId}}","title":"Garden clean-up","description":"Bring gloves.",
         "projectDate":"2026-12-31","area":"Cork","volunteersNeeded":2,"committedCount":1,
         "remainingNeed":1,"status":"Open","isFullySubscribed":false,"hasDatePassed":false,
         "publishedAtUtc":"2026-12-24T10:00:00+00:00","closedAtUtc":null,
         "organiserId":"0b7f3c52-8c11-4f0a-9d43-6a1f0c2e5b77","organiserName":"Ally",
         "isYours":false,"canCommit":true,"canClose":false,"canReview":false,"reviewTargets":[]}
        """;

    [Fact]
    public async Task Should_RenderProjectCreateFormAndPublishProject()
    {
        using var api = new StubApi(HttpStatusCode.OK, Profile)
        {
            Others = { ["/api/v1/places"] = """["Cork"]""" },
            Statuses = { [$"/api/v1{ProjectPath}"] = HttpStatusCode.NoContent }
        };
        await using WebApplicationFactory<CoopMarketWebEntryPoint> factory = CreateFactory(api);
        using HttpClient client = CreateClient(factory, Alice);

        string home = await client.GetStringAsync("/");
        Assert.Contains("href=\"/projects/new\">Start a project</a>", home);
        Assert.Contains("href=\"/projects\">Community projects</a>", home);

        string form = await client.GetStringAsync("/projects/new");
        Assert.Contains("name=\"projectDate\"", form);
        Assert.Contains("name=\"volunteersNeeded\"", form);

        (HttpStatusCode status, _) = await PostFormAsync(api, "/projects/new", "/projects/new", new()
        {
            ["id"] = ProjectId,
            ["title"] = "Garden clean-up",
            ["description"] = "Bring gloves.",
            ["projectDate"] = "2026-12-31",
            ["place"] = "Cork",
            ["volunteersNeeded"] = "3"
        }, Alice);

        Assert.Equal(HttpStatusCode.Redirect, status);
        Assert.Contains(api.Requests, request => request.StartsWith($"PUT /api/v1{ProjectPath} "));
    }

    [Fact]
    public async Task Should_ShowNearbyProjectsWithRemainingNeedAndFullySubscribedStatus()
    {
        using var api = new StubApi(HttpStatusCode.OK, OpenProjectJson)
        {
            Others =
            {
                ["/api/v1/places"] = """["Cork"]""",
                ["/api/v1/projects/nearby"] = $$"""
                    {"place":"Cork","projects":[
                        {"id":"{{ProjectId}}","title":"Garden clean-up","projectDate":"2026-12-31",
                         "area":"Cork","distanceKm":0,"volunteersNeeded":2,"committedCount":1,
                         "remainingNeed":1,"status":"Open","organiserName":"Ally"},
                        {"id":"33333333-3333-3333-3333-333333333333","title":"Tree planting","projectDate":"2026-12-31",
                         "area":"Cobh","distanceKm":15,"volunteersNeeded":2,"committedCount":2,
                         "remainingNeed":0,"status":"FullySubscribed","organiserName":"Ally"}
                    ],"hasMore":false}
                    """
            }
        };
        await using WebApplicationFactory<CoopMarketWebEntryPoint> factory = CreateFactory(api);
        using HttpClient client = factory.CreateClient();

        string results = await client.GetStringAsync("/projects?place=Cork&radius=25");
        Assert.Contains("GET /api/v1/projects/nearby?place=Cork&radiusKm=25&page=1", api.Requests);
        Assert.Contains("Garden clean-up", results);
        Assert.Contains("1 volunteer still needed (1 of 2 committed)", results);
        Assert.Contains("Tree planting", results);
        Assert.Contains("Fully subscribed", results);

        string visitorDetails = await client.GetStringAsync(ProjectPath);
        Assert.Contains("Want to help?", visitorDetails);
        Assert.Contains("Sign in", visitorDetails);
    }

    [Fact]
    public async Task Should_LetVolunteerCommitAndShowFullySubscribedMessage()
    {
        using var api = new StubApi(HttpStatusCode.OK, OpenProjectJson)
        {
            Statuses = { [$"/api/v1{ProjectPath}/commitments"] = HttpStatusCode.NoContent }
        };
        await using WebApplicationFactory<CoopMarketWebEntryPoint> factory = CreateFactory(api);
        using HttpClient client = CreateClient(factory, "bob|api||Bob");

        string details = await client.GetStringAsync(ProjectPath);
        Assert.Contains(">Commit to help</button>", details);

        (HttpStatusCode status, _) = await PostFormAsync(
            api, ProjectPath, ProjectPath + "?handler=Commit", new() { ["note"] = "Bringing spades" }, "bob|api||Bob");
        Assert.Equal(HttpStatusCode.Redirect, status);
        Assert.Contains(api.Requests, request => request.StartsWith($"POST /api/v1{ProjectPath}/commitments "));

        string fullJson = OpenProjectJson
            .Replace("\"status\":\"Open\"", "\"status\":\"FullySubscribed\"")
            .Replace("\"isFullySubscribed\":false", "\"isFullySubscribed\":true")
            .Replace("\"canCommit\":true", "\"canCommit\":false")
            .Replace("\"remainingNeed\":1", "\"remainingNeed\":0");
        using var fullApi = new StubApi(HttpStatusCode.OK, fullJson);
        await using WebApplicationFactory<CoopMarketWebEntryPoint> fullFactory = CreateFactory(fullApi);
        using HttpClient fullClient = CreateClient(fullFactory, "bob|api||Bob");
        string fullHtml = await fullClient.GetStringAsync(ProjectPath);
        Assert.Contains("no longer accepting new active commitments", fullHtml);
    }

    [Fact]
    public async Task Should_ShowCloseActionAndMutualReviewsAfterClosing()
    {
        string closableJson = OpenProjectJson
            .Replace("\"isYours\":false", "\"isYours\":true")
            .Replace("\"canCommit\":true", "\"canCommit\":false")
            .Replace("\"hasDatePassed\":false", "\"hasDatePassed\":true")
            .Replace("\"canClose\":false", "\"canClose\":true");
        using var closeApi = new StubApi(HttpStatusCode.OK, closableJson)
        {
            Statuses = { [$"/api/v1{ProjectPath}/close"] = HttpStatusCode.NoContent }
        };
        await using WebApplicationFactory<CoopMarketWebEntryPoint> closeFactory = CreateFactory(closeApi);
        using HttpClient closeClient = CreateClient(closeFactory, Alice);
        string closableHtml = await closeClient.GetStringAsync(ProjectPath);
        Assert.Contains("Close project", closableHtml);

        const string bobId = "44444444-4444-4444-4444-444444444444";
        string closedJson = $$"""
            {"id":"{{ProjectId}}","title":"Garden clean-up","description":"Bring gloves.",
             "projectDate":"2026-12-01","area":"Cork","volunteersNeeded":1,"committedCount":1,
             "remainingNeed":0,"status":"Closed","isFullySubscribed":true,"hasDatePassed":true,
             "publishedAtUtc":"2026-11-01T10:00:00+00:00","closedAtUtc":"2026-12-02T10:00:00+00:00",
             "organiserId":"0b7f3c52-8c11-4f0a-9d43-6a1f0c2e5b77","organiserName":"Ally",
             "isYours":true,"canCommit":false,"canClose":false,"canReview":true,
             "reviewTargets":[{"memberId":"{{bobId}}","memberName":"Bobby","yourReview":null,"theirReview":null}]}
            """;
        using var reviewApi = new StubApi(HttpStatusCode.OK, closedJson)
        {
            Statuses = { [$"/api/v1{ProjectPath}/reviews/{bobId}"] = HttpStatusCode.NoContent }
        };
        await using WebApplicationFactory<CoopMarketWebEntryPoint> reviewFactory = CreateFactory(reviewApi);
        using HttpClient reviewClient = CreateClient(reviewFactory, Alice);
        string closedHtml = await reviewClient.GetStringAsync(ProjectPath);
        Assert.Contains("Review Bobby", closedHtml);
        Assert.Contains($"id=\"rating-{bobId}\"", closedHtml);
        Assert.Contains($"id=\"comment-{bobId}\"", closedHtml);

        (HttpStatusCode status, _) = await PostFormAsync(
            reviewApi,
            ProjectPath,
            ProjectPath + "?handler=Review",
            new() { ["subjectId"] = bobId, ["rating"] = "5", ["comment"] = "Great help" },
            Alice);
        Assert.Equal(HttpStatusCode.Redirect, status);
        Assert.Contains(reviewApi.Requests, request => request.StartsWith($"PUT /api/v1{ProjectPath}/reviews/{bobId} "));
    }

    [Fact]
    public async Task Should_ShowOrganiserVolunteerManagementAndCancelAction()
    {
        const string bobId = "44444444-4444-4444-4444-444444444444";
        string manageJson = $$"""
            {"id":"{{ProjectId}}","title":"Garden clean-up","description":"Bring gloves.",
             "projectDate":"2026-12-31","area":"Cork","volunteersNeeded":2,"committedCount":1,
             "remainingNeed":1,"status":"Open","isFullySubscribed":false,"hasDatePassed":false,
             "publishedAtUtc":"2026-12-24T10:00:00+00:00","closedAtUtc":null,
             "organiserId":"0b7f3c52-8c11-4f0a-9d43-6a1f0c2e5b77","organiserName":"Ally",
             "isYours":true,"canCommit":false,"canClose":false,"canCancel":true,"canReview":false,"reviewTargets":[],
             "volunteers":[{"memberId":"{{bobId}}","displayName":"Bobby","status":"Committed",
             "note":"Bringing shears","committedAtUtc":"2026-12-25T10:00:00+00:00",
             "reviews":{"count":3,"average":4.7} }]}
            """;
        using var api = new StubApi(HttpStatusCode.OK, manageJson)
        {
            Statuses = { [$"/api/v1{ProjectPath}/cancel"] = HttpStatusCode.NoContent }
        };
        await using WebApplicationFactory<CoopMarketWebEntryPoint> factory = CreateFactory(api);
        using HttpClient client = CreateClient(factory, Alice);

        string html = await client.GetStringAsync(ProjectPath);
        Assert.Contains("Volunteers", html);
        Assert.Contains("Bobby", html);
        Assert.Contains("4.7", html);
        Assert.Contains("Bringing shears", html);
        Assert.Contains("Cancel project", html);

        (HttpStatusCode status, _) = await PostFormAsync(
            api, ProjectPath, ProjectPath + "?handler=Cancel", new(), Alice);
        Assert.Equal(HttpStatusCode.Redirect, status);
        Assert.Contains($"POST /api/v1{ProjectPath}/cancel", api.Requests);
    }

    [Fact]
    public async Task Should_OfferWaitlistWhenFull_And_ShowSignedInCommitments()
    {
        string fullJson = OpenProjectJson
            .Replace("\"status\":\"Open\"", "\"status\":\"FullySubscribed\"")
            .Replace("\"isFullySubscribed\":false", "\"isFullySubscribed\":true")
            .Replace("\"canCommit\":true", "\"canCommit\":false")
            .Replace("\"remainingNeed\":1", "\"remainingNeed\":0")
            .Replace("\"reviewTargets\":[]", "\"reviewTargets\":[],\"canJoinWaitlist\":true,\"waitlistCount\":0");
        using var api = new StubApi(HttpStatusCode.OK, fullJson)
        {
            Statuses = { [$"/api/v1{ProjectPath}/waitlist"] = HttpStatusCode.NoContent }
        };
        await using WebApplicationFactory<CoopMarketWebEntryPoint> factory = CreateFactory(api);
        using HttpClient client = CreateClient(factory, "bob|api||Bob");

        string fullHtml = await client.GetStringAsync(ProjectPath);
        Assert.Contains("Join waiting list", fullHtml);

        (HttpStatusCode status, _) = await PostFormAsync(
            api, ProjectPath, ProjectPath + "?handler=Waitlist", new() { ["note"] = "Free Saturday" }, "bob|api||Bob");
        Assert.Equal(HttpStatusCode.Redirect, status);
        Assert.Contains(api.Requests, request => request.StartsWith($"POST /api/v1{ProjectPath}/waitlist "));

        string waitlistedJson = fullJson
            .Replace("\"canJoinWaitlist\":true", "\"canJoinWaitlist\":false")
            .Replace("\"reviewTargets\":[]", "\"reviewTargets\":[],\"yourCommitmentStatus\":\"Waitlisted\"");
        using var waitlistedApi = new StubApi(HttpStatusCode.OK, waitlistedJson)
        {
            Others =
            {
                ["/api/v1/places"] = """["Cork"]""",
                ["/api/v1/projects/mine"] = $$"""[{"projectId":"{{ProjectId}}","title":"Garden clean-up","projectDate":"2026-12-31","area":"Cork","volunteersNeeded":2,"committedCount":2,"remainingNeed":0,"projectStatus":"FullySubscribed","commitmentStatus":"Waitlisted"}]""",
                ["/api/v1/projects/nearby"] = """{"place":"Cork","projects":[],"hasMore":false}"""
            }
        };
        await using WebApplicationFactory<CoopMarketWebEntryPoint> waitlistedFactory = CreateFactory(waitlistedApi);
        using HttpClient waitlistedClient = CreateClient(waitlistedFactory, "bob|api||Bob");

        Assert.Contains("You are on the waiting list", await waitlistedClient.GetStringAsync(ProjectPath));
        string indexHtml = await waitlistedClient.GetStringAsync("/projects?place=Cork&radius=25");
        Assert.Contains("Your community projects", indexHtml);
        Assert.Contains("On waiting list", indexHtml);
    }

    [Fact]
    public async Task Should_AllowWithdrawalBeforeDate_And_RefuseAfterProjectDate()
    {
        string committedJson = OpenProjectJson
            .Replace("\"canCommit\":true", "\"canCommit\":false")
            .Replace("\"reviewTargets\":[]", "\"reviewTargets\":[],\"yourCommitmentStatus\":\"Committed\",\"canWithdraw\":true");
        using var api = new StubApi(HttpStatusCode.OK, committedJson)
        {
            Statuses = { [$"/api/v1{ProjectPath}/commitments/mine"] = HttpStatusCode.NoContent }
        };
        await using WebApplicationFactory<CoopMarketWebEntryPoint> factory = CreateFactory(api);
        using HttpClient client = CreateClient(factory, "bob|api||Bob");

        string upcomingHtml = await client.GetStringAsync(ProjectPath);
        Assert.Contains("Withdraw commitment", upcomingHtml);

        (HttpStatusCode status, _) = await PostFormAsync(
            api, ProjectPath, ProjectPath + "?handler=Withdraw", new(), "bob|api||Bob");
        Assert.Equal(HttpStatusCode.Redirect, status);
        Assert.Contains($"DELETE /api/v1{ProjectPath}/commitments/mine", api.Requests);

        string pastJson = committedJson
            .Replace("\"hasDatePassed\":false", "\"hasDatePassed\":true")
            .Replace("\"canWithdraw\":true", "\"canWithdraw\":false");
        using var pastApi = new StubApi(HttpStatusCode.OK, pastJson);
        await using WebApplicationFactory<CoopMarketWebEntryPoint> pastFactory = CreateFactory(pastApi);
        using HttpClient pastClient = CreateClient(pastFactory, "bob|api||Bob");
        string pastHtml = await pastClient.GetStringAsync(ProjectPath);
        Assert.DoesNotContain("Withdraw commitment", pastHtml);
        Assert.Contains("Please contact", pastHtml);
        Assert.Contains("Ally", pastHtml);

        string reopenedWaitlistJson = OpenProjectJson
            .Replace("\"reviewTargets\":[]", "\"reviewTargets\":[],\"yourCommitmentStatus\":\"Waitlisted\",\"canWithdraw\":true");
        using var reopenedApi = new StubApi(HttpStatusCode.OK, reopenedWaitlistJson);
        await using WebApplicationFactory<CoopMarketWebEntryPoint> reopenedFactory = CreateFactory(reopenedApi);
        using HttpClient reopenedClient = CreateClient(reopenedFactory, "bob|api||Bob");
        string reopenedHtml = await reopenedClient.GetStringAsync(ProjectPath);
        Assert.Contains("Commit to help", reopenedHtml);
        Assert.Contains("Leave waiting list", reopenedHtml);
    }
}
