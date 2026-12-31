using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using CoopMarket.Api;
using CoopMarket.Api.Modules.Sharing;
using CoopMarket.Api.Modules.Sharing.Data;
using CoopMarket.Modules;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Time.Testing;

namespace CoopMarket.Platform.IntegrationTests;

[Collection(SqlServerCollection.Name)]
public sealed class ProjectTests : IAsyncLifetime
{
    private readonly FakeTimeProvider _clock = new(new DateTimeOffset(2026, 7, 1, 12, 0, 0, TimeSpan.Zero))
    {
        AutoAdvanceAmount = TimeSpan.FromMilliseconds(1)
    };

    private readonly string _connectionString;
    private readonly WebApplicationFactory<CoopMarketApiEntryPoint> _factory;

    private HttpClient _alice = null!;
    private HttpClient _bob = null!;
    private HttpClient _carol = null!;
    private HttpClient _admin = null!;

    public ProjectTests(SqlServerFixture sqlServer)
    {
        _connectionString = sqlServer.ConnectionStringFor($"CoopMarket_{Guid.NewGuid():N}");
        _factory = new WebApplicationFactory<CoopMarketApiEntryPoint>().WithWebHostBuilder(builder =>
        {
            builder.UseEnvironment("Development");
            builder.UseSetting("Verification:EvidenceKey", ApiFactory.EvidenceKey);
            builder.UseSetting("AccountDeletion:ClientSecret", "only for tests");
            builder.UseSetting("Suspension:ContactEmail", "help@example.com");
            builder.UseSetting($"ConnectionStrings:{ModuleDatabaseExtensions.ConnectionName}", _connectionString);
            builder.UseTestAuthentication();
            builder.ConfigureTestServices(services => services.AddSingleton<TimeProvider>(_clock));
        });
    }

    public async Task InitializeAsync()
    {
        _alice = await SignInAsync("alice", "Ally");
        _bob = await SignInAsync("bob", "Bobby");
        _carol = await SignInAsync("carol", "Caz");
        _admin = ClientFor("admin|api|SysAdmin");
    }

    public async Task DisposeAsync()
    {
        await _factory.DisposeAsync();
        await using var db = new SharingDbContext(
            new DbContextOptionsBuilder<SharingDbContext>().UseSqlServer(_connectionString).Options);
        await db.Database.EnsureDeletedAsync();
    }

    [Fact]
    public async Task Should_PublishProjectIdempotently_And_RejectAnotherMemberOrInvalidInput()
    {
        Guid id = Guid.NewGuid();
        var body = ProjectBody(title: "Park clean-up", description: "Pick litter and plant bulbs.", daysAhead: 7, place: "Cork", volunteersNeeded: 3);

        Assert.Equal(HttpStatusCode.NoContent, (await _alice.PutAsJsonAsync($"/api/v1/projects/{id}", body)).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await _alice.PutAsJsonAsync($"/api/v1/projects/{id}", body)).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await _bob.PutAsJsonAsync($"/api/v1/projects/{id}", body)).StatusCode);

        JsonElement project = await _bob.GetFromJsonAsync<JsonElement>($"/api/v1/projects/{id}");
        Assert.Equal("Park clean-up", project.GetProperty("title").GetString());
        Assert.Equal("Cork", project.GetProperty("area").GetString());
        Assert.Equal(3, project.GetProperty("volunteersNeeded").GetInt32());
        Assert.Equal(3, project.GetProperty("remainingNeed").GetInt32());
        Assert.Equal("Open", project.GetProperty("status").GetString());
        Assert.DoesNotContain("latitude", project.GetRawText(), StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("longitude", project.GetRawText(), StringComparison.OrdinalIgnoreCase);

        Guid badId = Guid.NewGuid();
        using HttpResponseMessage invalid = await _alice.PutAsJsonAsync($"/api/v1/projects/{badId}", ProjectBody(title: "", volunteersNeeded: 0));
        Assert.Equal(HttpStatusCode.BadRequest, invalid.StatusCode);
    }

    [Fact]
    public async Task Should_DiscoverNearbyProjectsOrderedByDistance_And_FilterOpenAndBlocked()
    {
        Guid corkId = Guid.NewGuid();
        Guid cobhId = Guid.NewGuid();
        Guid galwayId = Guid.NewGuid();
        Guid pastId = Guid.NewGuid();
        Guid carolId = await MemberIdAsync(_carol);

        await PublishAsync(_alice, corkId, ProjectBody(title: "Cork project", daysAhead: 5, place: "Cork", volunteersNeeded: 1));
        await PublishAsync(_carol, cobhId, ProjectBody(title: "Cobh project", daysAhead: 5, place: "Cobh, Co. Cork", volunteersNeeded: 2));
        await PublishAsync(_alice, galwayId, ProjectBody(title: "Galway project", daysAhead: 5, place: "Galway", volunteersNeeded: 2));
        await PublishAsync(_alice, pastId, ProjectBody(title: "Past project", daysAhead: 1, place: "Cork", volunteersNeeded: 2));

        // Fill Cork project so openOnly filters it out.
        Assert.Equal(HttpStatusCode.NoContent, (await _bob.PostAsJsonAsync($"/api/v1/projects/{corkId}/commitments", new { note = "Bringing spades" })).StatusCode);

        JsonElement[] all = await SearchAsync(ClientFor(null), "Cork", radiusKm: 25, openOnly: false);
        Assert.Equal(["Past project", "Cork project", "Cobh project"], all.Select(item => item.GetProperty("title").GetString()));
        Assert.Equal(0, all[1].GetProperty("remainingNeed").GetInt32());
        Assert.Equal("FullySubscribed", all[1].GetProperty("status").GetString());
        Assert.True(all[1].GetProperty("distanceKm").GetInt32() <= all[2].GetProperty("distanceKm").GetInt32());

        JsonElement[] open = await SearchAsync(ClientFor(null), "Cork", radiusKm: 25, openOnly: true);
        Assert.Equal(["Past project", "Cobh project"], open.Select(item => item.GetProperty("title").GetString()));

        // Bob blocks Carol, so Carol's Cobh project disappears for Bob.
        Assert.Equal(HttpStatusCode.NoContent, (await _bob.PutAsync($"/api/v1/members/{carolId}/block", null)).StatusCode);
        JsonElement[] unblocked = await SearchAsync(_bob, "Cork", radiusKm: 25, openOnly: false);
        Assert.DoesNotContain(unblocked, item => item.GetProperty("title").GetString() == "Cobh project");

        // Advance past the "Past project" date so it no longer appears in nearby results.
        _clock.Advance(TimeSpan.FromDays(2));
        JsonElement[] current = await SearchAsync(ClientFor(null), "Cork", radiusKm: 25, openOnly: false);
        Assert.DoesNotContain(current, item => item.GetProperty("title").GetString() == "Past project");
    }

    [Fact]
    public async Task Should_MarkProjectFullySubscribedAndRefuseExtraOrBlockedCommits()
    {
        HttpClient dan = await SignInAsync("dan", "Danny");
        Guid id = Guid.NewGuid();
        Guid aliceId = await MemberIdAsync(_alice);
        await PublishAsync(_alice, id, ProjectBody(title: "Hedge planting", daysAhead: 7, place: "Cork", volunteersNeeded: 2));

        // Organiser cannot commit to their own project.
        Assert.Equal(HttpStatusCode.Conflict, (await _alice.PostAsJsonAsync($"/api/v1/projects/{id}/commitments", new { })).StatusCode);

        // First volunteer commits twice (idempotent).
        Assert.Equal(HttpStatusCode.NoContent, (await _bob.PostAsJsonAsync($"/api/v1/projects/{id}/commitments", new { note = "Happy to help" })).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await _bob.PostAsJsonAsync($"/api/v1/projects/{id}/commitments", new { note = "Happy to help" })).StatusCode);

        JsonElement afterOne = await _carol.GetFromJsonAsync<JsonElement>($"/api/v1/projects/{id}");
        Assert.Equal(1, afterOne.GetProperty("committedCount").GetInt32());
        Assert.Equal(1, afterOne.GetProperty("remainingNeed").GetInt32());
        Assert.Equal("Open", afterOne.GetProperty("status").GetString());

        // Block check: Alice blocks Dan, Dan's commit is refused with 409 without disclosing the block.
        Guid danId = await MemberIdAsync(dan);
        Assert.Equal(HttpStatusCode.NoContent, (await _alice.PutAsync($"/api/v1/members/{danId}/block", null)).StatusCode);
        using HttpResponseMessage blockedCommit = await dan.PostAsJsonAsync($"/api/v1/projects/{id}/commitments", new { });
        Assert.Equal(HttpStatusCode.Conflict, blockedCommit.StatusCode);
        Assert.DoesNotContain("block", await blockedCommit.Content.ReadAsStringAsync(), StringComparison.OrdinalIgnoreCase);

        // Second volunteer fills the final spot.
        Assert.Equal(HttpStatusCode.NoContent, (await _carol.PostAsJsonAsync($"/api/v1/projects/{id}/commitments", new { })).StatusCode);

        JsonElement full = await _bob.GetFromJsonAsync<JsonElement>($"/api/v1/projects/{id}");
        Assert.Equal("FullySubscribed", full.GetProperty("status").GetString());
        Assert.True(full.GetProperty("isFullySubscribed").GetBoolean());
        Assert.Equal(0, full.GetProperty("remainingNeed").GetInt32());

        // Extra volunteer is refused with "fully subscribed" problem detail.
        HttpClient eve = await SignInAsync("eve", "Evie");
        using HttpResponseMessage refused = await eve.PostAsJsonAsync($"/api/v1/projects/{id}/commitments", new { });
        Assert.Equal(HttpStatusCode.Conflict, refused.StatusCode);
        Assert.Contains("fully subscribed", await refused.Content.ReadAsStringAsync(), StringComparison.OrdinalIgnoreCase);

        // Organiser received ProjectCommitmentReceived alerts.
        Assert.Equal(2, (await AlertKindsAsync(_alice)).Count(kind => kind == "ProjectCommitmentReceived"));
        Assert.Equal(aliceId, full.GetProperty("organiserId").GetGuid());
    }

    [Fact]
    public async Task Should_AllowOnlyOneCommit_When_TwoVolunteersRaceForFinalSpot()
    {
        Guid id = Guid.NewGuid();
        await PublishAsync(_alice, id, ProjectBody(title: "Final spot race", daysAhead: 7, place: "Cork", volunteersNeeded: 1));

        Task<HttpResponseMessage> bobCommit = _bob.PostAsJsonAsync($"/api/v1/projects/{id}/commitments", new { });
        Task<HttpResponseMessage> carolCommit = _carol.PostAsJsonAsync($"/api/v1/projects/{id}/commitments", new { });
        HttpResponseMessage[] responses = await Task.WhenAll(bobCommit, carolCommit);

        Assert.Equal(1, responses.Count(response => response.StatusCode == HttpStatusCode.NoContent));
        Assert.Equal(1, responses.Count(response => response.StatusCode == HttpStatusCode.Conflict));

        JsonElement project = await _alice.GetFromJsonAsync<JsonElement>($"/api/v1/projects/{id}");
        Assert.Equal(1, project.GetProperty("committedCount").GetInt32());
        Assert.Equal("FullySubscribed", project.GetProperty("status").GetString());
    }

    [Fact]
    public async Task Should_CloseAfterProjectDateAndEnableMutualReviewsInReputationAndProfile()
    {
        Guid id = Guid.NewGuid();
        Guid aliceId = await MemberIdAsync(_alice);
        Guid bobId = await MemberIdAsync(_bob);
        Guid carolId = await MemberIdAsync(_carol);
        HttpClient outsider = await SignInAsync("dan", "Danny");

        await PublishAsync(_alice, id, ProjectBody(title: "River bank tidy", daysAhead: 2, place: "Cork", volunteersNeeded: 2));
        Assert.Equal(HttpStatusCode.NoContent, (await _bob.PostAsJsonAsync($"/api/v1/projects/{id}/commitments", new { })).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await _carol.PostAsJsonAsync($"/api/v1/projects/{id}/commitments", new { })).StatusCode);

        // Cannot close before date has passed, non-organiser gets 403, cannot review before close.
        Assert.Equal(HttpStatusCode.Conflict, (await _alice.PostAsync($"/api/v1/projects/{id}/close", null)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await _bob.PostAsync($"/api/v1/projects/{id}/close", null)).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await _bob.PutAsJsonAsync($"/api/v1/projects/{id}/reviews/{aliceId}", new { rating = 5, comment = "Too early" })).StatusCode);

        // Advance past project date and close.
        _clock.Advance(TimeSpan.FromDays(3));
        Assert.Equal(HttpStatusCode.NoContent, (await _alice.PostAsync($"/api/v1/projects/{id}/close", null)).StatusCode);
        Assert.Contains("ProjectClosed", await AlertKindsAsync(_bob));
        Assert.Contains("ProjectClosed", await AlertKindsAsync(_carol));

        // Mutual reviews succeed; outsider gets 403; volunteer-to-volunteer gets 409.
        Assert.Equal(HttpStatusCode.NoContent, (await _bob.PutAsJsonAsync($"/api/v1/projects/{id}/reviews/{aliceId}", new { rating = 5, comment = "Great organiser" })).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await _alice.PutAsJsonAsync($"/api/v1/projects/{id}/reviews/{bobId}", new { rating = 4, comment = "Reliable volunteer" })).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await outsider.PutAsJsonAsync($"/api/v1/projects/{id}/reviews/{aliceId}", new { rating = 1, comment = "Not there" })).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await _bob.PutAsJsonAsync($"/api/v1/projects/{id}/reviews/{carolId}", new { rating = 5, comment = "Peer" })).StatusCode);

        // Edit existing review.
        Assert.Equal(HttpStatusCode.NoContent, (await _bob.PutAsJsonAsync($"/api/v1/projects/{id}/reviews/{aliceId}", new { rating = 4, comment = "Really well organised" })).StatusCode);

        // Reviews flow into alerts, member reviews endpoint, and reputation summary.
        Assert.Contains("ProjectReviewReceived", await AlertKindsAsync(_alice));
        Assert.Contains("ProjectReviewReceived", await AlertKindsAsync(_bob));

        JsonElement aliceReviews = await _bob.GetFromJsonAsync<JsonElement>($"/api/v1/members/{aliceId}/reviews");
        Assert.Equal(1, aliceReviews.GetProperty("summary").GetProperty("count").GetInt32());
        Assert.Equal(4.0, aliceReviews.GetProperty("summary").GetProperty("average").GetDouble());
        JsonElement savedReview = Assert.Single(aliceReviews.GetProperty("reviews").EnumerateArray());
        Assert.Equal("Really well organised", savedReview.GetProperty("comment").GetString());
        Assert.Equal("Bobby", savedReview.GetProperty("authorName").GetString());
        Assert.NotEqual(JsonValueKind.Null, savedReview.GetProperty("editedAtUtc").ValueKind);

        JsonElement bobView = await _bob.GetFromJsonAsync<JsonElement>($"/api/v1/projects/{id}");
        Assert.True(bobView.GetProperty("canReview").GetBoolean());
        JsonElement bobTarget = Assert.Single(bobView.GetProperty("reviewTargets").EnumerateArray());
        Assert.Equal(aliceId, bobTarget.GetProperty("memberId").GetGuid());
        Assert.Equal("Reliable volunteer", bobTarget.GetProperty("theirReview").GetProperty("comment").GetString());
    }

    [Fact]
    public async Task Should_HideProjectWhenOrganiserSuspended_And_ReleaseCommitmentWhenVolunteerErased()
    {
        Guid id = Guid.NewGuid();
        Guid aliceId = await MemberIdAsync(_alice);
        Guid bobId = await MemberIdAsync(_bob);
        await PublishAsync(_alice, id, ProjectBody(title: "Hall painting", daysAhead: 7, place: "Cork", volunteersNeeded: 1));
        Assert.Equal(HttpStatusCode.NoContent, (await _bob.PostAsJsonAsync($"/api/v1/projects/{id}/commitments", new { note = "Rollers" })).StatusCode);

        // Suspending organiser hides the project from public discovery; reinstating restores it.
        Guid suspensionId = Guid.NewGuid();
        Assert.Equal(HttpStatusCode.NoContent, (await _admin.PutAsJsonAsync($"/api/v1/suspensions/{suspensionId}", new { memberId = aliceId, reason = "Testing", privateNote = "Test" })).StatusCode);
        Assert.Empty(await SearchAsync(ClientFor(null), "Cork", radiusKm: 25, openOnly: false));
        Assert.Equal(HttpStatusCode.NoContent, (await _admin.PostAsync($"/api/v1/suspensions/{suspensionId}/ending", null)).StatusCode);
        Assert.Single(await SearchAsync(ClientFor(null), "Cork", radiusKm: 25, openOnly: false));

        // Erasing Bob releases his commitment and reopens the project.
        await using (AsyncServiceScope scope = _factory.Services.CreateAsyncScope())
            await scope.ServiceProvider.GetRequiredService<IProjectDirectory>().EraseAsync(bobId, CancellationToken.None);

        JsonElement reopened = await _alice.GetFromJsonAsync<JsonElement>($"/api/v1/projects/{id}");
        Assert.Equal("Open", reopened.GetProperty("status").GetString());
        Assert.Equal(0, reopened.GetProperty("committedCount").GetInt32());
        Assert.Equal(1, reopened.GetProperty("remainingNeed").GetInt32());
    }

    [Fact]
    public async Task Should_ShowVolunteersWithReputationToOrganiser_And_HideThemFromOthers()
    {
        Guid reviewProjectId = Guid.NewGuid();
        Guid activeProjectId = Guid.NewGuid();
        Guid aliceId = await MemberIdAsync(_alice);
        Guid bobId = await MemberIdAsync(_bob);

        // Create a past closed project so Bob has a real reputation summary.
        await PublishAsync(_alice, reviewProjectId, ProjectBody(title: "Earlier clean-up", daysAhead: 0, place: "Cork", volunteersNeeded: 1));
        Assert.Equal(HttpStatusCode.NoContent, (await _bob.PostAsJsonAsync($"/api/v1/projects/{reviewProjectId}/commitments", new { })).StatusCode);
        _clock.Advance(TimeSpan.FromDays(2));
        Assert.Equal(HttpStatusCode.NoContent, (await _alice.PostAsync($"/api/v1/projects/{reviewProjectId}/close", null)).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await _alice.PutAsJsonAsync($"/api/v1/projects/{reviewProjectId}/reviews/{bobId}", new { rating = 5, comment = "Very dependable" })).StatusCode);

        await PublishAsync(_alice, activeProjectId, ProjectBody(title: "Hall painting", daysAhead: 7, place: "Cork", volunteersNeeded: 2));
        Assert.Equal(HttpStatusCode.NoContent, (await _bob.PostAsJsonAsync($"/api/v1/projects/{activeProjectId}/commitments", new { note = "Bringing ladders" })).StatusCode);

        JsonElement organiserView = await _alice.GetFromJsonAsync<JsonElement>($"/api/v1/projects/{activeProjectId}");
        Assert.True(organiserView.GetProperty("canCancel").GetBoolean());
        JsonElement volunteer = Assert.Single(organiserView.GetProperty("volunteers").EnumerateArray());
        Assert.Equal(bobId, volunteer.GetProperty("memberId").GetGuid());
        Assert.Equal("Bobby", volunteer.GetProperty("displayName").GetString());
        Assert.Equal("Committed", volunteer.GetProperty("status").GetString());
        Assert.Equal("Bringing ladders", volunteer.GetProperty("note").GetString());
        Assert.Equal(1, volunteer.GetProperty("reviews").GetProperty("count").GetInt32());
        Assert.Equal(5.0, volunteer.GetProperty("reviews").GetProperty("average").GetDouble());

        JsonElement otherView = await _carol.GetFromJsonAsync<JsonElement>($"/api/v1/projects/{activeProjectId}");
        Assert.False(otherView.GetProperty("canCancel").GetBoolean());
        Assert.Empty(otherView.GetProperty("volunteers").EnumerateArray());
        Assert.Equal(aliceId, otherView.GetProperty("organiserId").GetGuid());
    }

    [Fact]
    public async Task Should_CancelProjectReleaseCommitmentsAndNotifyVolunteers()
    {
        Guid id = Guid.NewGuid();
        await PublishAsync(_alice, id, ProjectBody(title: "Cancelled planting", daysAhead: 7, place: "Cork", volunteersNeeded: 2));
        Assert.Equal(HttpStatusCode.NoContent, (await _bob.PostAsJsonAsync($"/api/v1/projects/{id}/commitments", new { })).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await _carol.PostAsJsonAsync($"/api/v1/projects/{id}/commitments", new { })).StatusCode);

        Assert.Equal(HttpStatusCode.Forbidden, (await _bob.PostAsync($"/api/v1/projects/{id}/cancel", null)).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await _alice.PostAsync($"/api/v1/projects/{id}/cancel", null)).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await _alice.PostAsync($"/api/v1/projects/{id}/cancel", null)).StatusCode);

        JsonElement cancelled = await _alice.GetFromJsonAsync<JsonElement>($"/api/v1/projects/{id}");
        Assert.Equal("Cancelled", cancelled.GetProperty("status").GetString());
        Assert.Equal(0, cancelled.GetProperty("committedCount").GetInt32());
        Assert.False(cancelled.GetProperty("canCancel").GetBoolean());
        Assert.Empty(cancelled.GetProperty("volunteers").EnumerateArray());
        Assert.Contains("ProjectCancelled", await AlertKindsAsync(_bob));
        Assert.Contains("ProjectCancelled", await AlertKindsAsync(_carol));
        Assert.Empty(await SearchAsync(ClientFor(null), "Cork", radiusKm: 25, openOnly: false));

        // Cannot cancel a closed project.
        Guid closedId = Guid.NewGuid();
        await PublishAsync(_alice, closedId, ProjectBody(title: "Completed tidy", daysAhead: 0, place: "Cork", volunteersNeeded: 1));
        _clock.Advance(TimeSpan.FromDays(2));
        Assert.Equal(HttpStatusCode.NoContent, (await _alice.PostAsync($"/api/v1/projects/{closedId}/close", null)).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await _alice.PostAsync($"/api/v1/projects/{closedId}/cancel", null)).StatusCode);
    }

    [Fact]
    public async Task Should_LetVolunteerJoinWaitlistWhenFull_And_ListActiveCommitments()
    {
        Guid id = Guid.NewGuid();
        Guid carolId = await MemberIdAsync(_carol);
        HttpClient dan = await SignInAsync("dan", "Danny");
        Guid danId = await MemberIdAsync(dan);
        await PublishAsync(_alice, id, ProjectBody(title: "Full garden dig", daysAhead: 7, place: "Cork", volunteersNeeded: 1));

        // Cannot join waitlist while project still has open spots.
        Assert.Equal(HttpStatusCode.Conflict, (await _bob.PostAsJsonAsync($"/api/v1/projects/{id}/waitlist", new { })).StatusCode);

        // Fill the project.
        Assert.Equal(HttpStatusCode.NoContent, (await _bob.PostAsJsonAsync($"/api/v1/projects/{id}/commitments", new { })).StatusCode);

        // Organiser cannot join own waitlist; blocked member gets 409 without disclosing block.
        Assert.Equal(HttpStatusCode.Conflict, (await _alice.PostAsJsonAsync($"/api/v1/projects/{id}/waitlist", new { })).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await _alice.PutAsync($"/api/v1/members/{danId}/block", null)).StatusCode);
        using HttpResponseMessage blockedWaitlist = await dan.PostAsJsonAsync($"/api/v1/projects/{id}/waitlist", new { });
        Assert.Equal(HttpStatusCode.Conflict, blockedWaitlist.StatusCode);
        Assert.DoesNotContain("block", await blockedWaitlist.Content.ReadAsStringAsync(), StringComparison.OrdinalIgnoreCase);

        // Carol joins waitlist (idempotent).
        Assert.Equal(HttpStatusCode.NoContent, (await _carol.PostAsJsonAsync($"/api/v1/projects/{id}/waitlist", new { note = "Free after 10am" })).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await _carol.PostAsJsonAsync($"/api/v1/projects/{id}/waitlist", new { note = "Free after 10am" })).StatusCode);

        JsonElement carolView = await _carol.GetFromJsonAsync<JsonElement>($"/api/v1/projects/{id}");
        Assert.Equal("Waitlisted", carolView.GetProperty("yourCommitmentStatus").GetString());
        Assert.False(carolView.GetProperty("canJoinWaitlist").GetBoolean());
        Assert.Equal(1, carolView.GetProperty("waitlistCount").GetInt32());

        JsonElement[] carolMine = await _carol.GetFromJsonAsync<JsonElement[]>("/api/v1/projects/mine") ?? [];
        JsonElement mineItem = Assert.Single(carolMine);
        Assert.Equal(id, mineItem.GetProperty("projectId").GetGuid());
        Assert.Equal("Waitlisted", mineItem.GetProperty("commitmentStatus").GetString());

        JsonElement organiserView = await _alice.GetFromJsonAsync<JsonElement>($"/api/v1/projects/{id}");
        Assert.Contains(
            organiserView.GetProperty("volunteers").EnumerateArray(),
            row => row.GetProperty("memberId").GetGuid() == carolId && row.GetProperty("status").GetString() == "Waitlisted");
        Assert.Contains("ProjectWaitlistJoined", await AlertKindsAsync(_alice));
    }

    [Fact]
    public async Task Should_ReopenSpotAndAlertWaitlistOnWithdraw_And_RefuseAfterProjectDate()
    {
        Guid id = Guid.NewGuid();
        await PublishAsync(_alice, id, ProjectBody(title: "Beach clean", daysAhead: 2, place: "Cork", volunteersNeeded: 1));
        Assert.Equal(HttpStatusCode.NoContent, (await _bob.PostAsJsonAsync($"/api/v1/projects/{id}/commitments", new { })).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await _carol.PostAsJsonAsync($"/api/v1/projects/{id}/waitlist", new { })).StatusCode);

        // Bob withdraws before project date: organiser is alerted, spot reopens, waitlist is alerted.
        Assert.Equal(HttpStatusCode.NoContent, (await _bob.DeleteAsync($"/api/v1/projects/{id}/commitments/mine")).StatusCode);
        JsonElement reopened = await _carol.GetFromJsonAsync<JsonElement>($"/api/v1/projects/{id}");
        Assert.Equal("Open", reopened.GetProperty("status").GetString());
        Assert.Equal(0, reopened.GetProperty("committedCount").GetInt32());
        Assert.Equal(1, reopened.GetProperty("remainingNeed").GetInt32());
        Assert.True(reopened.GetProperty("canCommit").GetBoolean());
        Assert.True(reopened.GetProperty("canWithdraw").GetBoolean());
        Assert.Contains("ProjectCommitmentWithdrawn", await AlertKindsAsync(_alice));
        Assert.Contains("ProjectSpotOpened", await AlertKindsAsync(_carol));

        // Waitlisted Carol commits to claim the reopened spot.
        Assert.Equal(HttpStatusCode.NoContent, (await _carol.PostAsJsonAsync($"/api/v1/projects/{id}/commitments", new { })).StatusCode);
        JsonElement claimed = await _alice.GetFromJsonAsync<JsonElement>($"/api/v1/projects/{id}");
        Assert.Equal("FullySubscribed", claimed.GetProperty("status").GetString());
        Assert.Equal(1, claimed.GetProperty("committedCount").GetInt32());

        // Leaving waitlist before project date does not affect committedCount or alert spot opened.
        Assert.Equal(HttpStatusCode.NoContent, (await _bob.PostAsJsonAsync($"/api/v1/projects/{id}/waitlist", new { })).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await _bob.DeleteAsync($"/api/v1/projects/{id}/commitments/mine")).StatusCode);
        JsonElement afterWaitlistLeave = await _alice.GetFromJsonAsync<JsonElement>($"/api/v1/projects/{id}");
        Assert.Equal(1, afterWaitlistLeave.GetProperty("committedCount").GetInt32());
        Assert.Equal(0, afterWaitlistLeave.GetProperty("waitlistCount").GetInt32());

        // Once project date passes, withdrawal is refused and directs volunteer to contact the organiser.
        _clock.Advance(TimeSpan.FromDays(3));
        using HttpResponseMessage lateWithdraw = await _carol.DeleteAsync($"/api/v1/projects/{id}/commitments/mine");
        Assert.Equal(HttpStatusCode.Conflict, lateWithdraw.StatusCode);
        Assert.Contains("contact the project organiser", await lateWithdraw.Content.ReadAsStringAsync(), StringComparison.OrdinalIgnoreCase);

        JsonElement stillCommitted = await _carol.GetFromJsonAsync<JsonElement>($"/api/v1/projects/{id}");
        Assert.Equal("Committed", stillCommitted.GetProperty("yourCommitmentStatus").GetString());
        Assert.Equal(1, stillCommitted.GetProperty("committedCount").GetInt32());
    }

    private object ProjectBody(
        string title = "Community clean-up", string description = "Bring gloves.", int daysAhead = 7,
        string place = "Cork", int volunteersNeeded = 3) => new
    {
        title,
        description,
        projectDate = _clock.GetUtcNow().Date.AddDays(daysAhead).ToString("yyyy-MM-dd"),
        place,
        volunteersNeeded
    };

    private async Task PublishAsync(HttpClient client, Guid id, object body)
    {
        using HttpResponseMessage response = await client.PutAsJsonAsync($"/api/v1/projects/{id}", body);
        response.EnsureSuccessStatusCode();
    }

    private static async Task<JsonElement[]> SearchAsync(HttpClient client, string place, int radiusKm, bool openOnly) =>
        [
            .. (await client.GetFromJsonAsync<JsonElement>(
                    $"/api/v1/projects/nearby?place={Uri.EscapeDataString(place)}&radiusKm={radiusKm}" + (openOnly ? "&openOnly=true" : "")))
                .GetProperty("projects").EnumerateArray()
        ];

    private static async Task<Guid> MemberIdAsync(HttpClient client)
    {
        using HttpResponseMessage response = await client.PutAsJsonAsync("/api/v1/members/me", new { displayName = "Unused" });
        response.EnsureSuccessStatusCode();
        return (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();
    }

    private static async Task<string[]> AlertKindsAsync(HttpClient client)
    {
        JsonElement response = await client.GetFromJsonAsync<JsonElement>("/api/v1/alerts");
        return
        [
            .. response.GetProperty("alerts").EnumerateArray()
                .Concat(response.GetProperty("urgent").EnumerateArray())
                .Select(alert => alert.GetProperty("kind").GetString()!)
        ];
    }

    private async Task<HttpClient> SignInAsync(string account, string displayName)
    {
        HttpClient client = ClientFor(account + "|api");
        using HttpResponseMessage response = await client.PutAsJsonAsync("/api/v1/members/me", new { displayName });
        response.EnsureSuccessStatusCode();
        return client;
    }

    private HttpClient ClientFor(string? user)
    {
        HttpClient client = _factory.CreateClient();
        if (user is not null)
            client.DefaultRequestHeaders.Authorization = new(TestAuthHandler.SchemeName, user);
        return client;
    }
}
