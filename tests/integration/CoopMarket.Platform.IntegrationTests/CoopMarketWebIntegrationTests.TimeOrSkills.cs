using System.Net;
using CoopMarket.Web;
using Microsoft.AspNetCore.Mvc.Testing;

namespace CoopMarket.Platform.IntegrationTests;

public sealed partial class CoopMarketWebIntegrationTests
{
    private const string OfferPath = "/listings/new?kind=TimeOrSkills";
    private const string Offer = """
        {"id":"11111111-1111-1111-1111-111111111111","kind":"TimeOrSkills","title":"Bike repairs",
         "description":"I can fix punctures.","availabilityDescription":"Weekends & evenings","area":"Cork",
         "isAvailable":true,"publishedAtUtc":"2026-12-24T10:00:00+00:00","photoIds":[],
         "memberId":"0b7f3c52-8c11-4f0a-9d43-6a1f0c2e5b77","memberName":"Ally","isYours":true}
        """;

    [Fact]
    public async Task Should_AskForAvailabilityAndSendItWithoutPhotos_When_OfferingTimeOrSkills()
    {
        using var api = new StubApi(HttpStatusCode.OK, Profile)
        {
            Others = { ["/api/v1/places"] = """["Cork"]""" },
            Statuses = { [$"/api/v1{ListingPath}"] = HttpStatusCode.NoContent }
        };
        await using WebApplicationFactory<CoopMarketWebEntryPoint> factory = CreateFactory(api);
        using HttpClient client = CreateClient(factory, Alice);
        Assert.Contains($"href=\"{OfferPath}\">Offer time or skills</a>", await client.GetStringAsync("/"));
        string form = await client.GetStringAsync(OfferPath);
        Assert.Contains("name=\"kind\" value=\"TimeOrSkills\"", form);
        Assert.Contains("required", FindControlTag(form, "availabilityDescription"));
        Assert.DoesNotContain("required", FindControlTag(form, "photos"));
        Assert.DoesNotContain("Pickup area", form);
        Assert.DoesNotContain("name=\"useBy\"", form);

        (HttpStatusCode status, _) = await PostFormAsync(api, OfferPath, "/listings/new", new()
        {
            ["id"] = "11111111-1111-1111-1111-111111111111",
            ["kind"] = "TimeOrSkills",
            ["title"] = "Bike repairs",
            ["description"] = "I can fix punctures.",
            ["availabilityDescription"] = "Weekends",
            ["place"] = "Cork"
        }, Alice, multipart: true);

        Assert.Equal(HttpStatusCode.Redirect, status);
        string posted = Assert.Single(api.Requests, request => request.StartsWith($"PUT /api/v1{ListingPath} "));
        Assert.Contains("name=kind\r\n\r\nTimeOrSkills", posted);
        Assert.Contains("name=availabilityDescription\r\n\r\nWeekends", posted);
    }

    [Fact]
    public async Task Should_KeepTheOfferFormAndShowTheAvailabilityErrorWithoutRequiringPhotos()
    {
        using var api = new StubApi(HttpStatusCode.OK, Profile)
        {
            Others = { ["/api/v1/places"] = """["Cork"]""" },
            Respond = request => request.RequestUri?.AbsolutePath == $"/api/v1{ListingPath}"
                ? JsonResponse(HttpStatusCode.BadRequest, ValidationErrorJson("availabilityDescription", "Say when you can help."))
                : null
        };
        (HttpStatusCode status, string html) = await PostFormAsync(api, OfferPath, "/listings/new", new()
        {
            ["id"] = "11111111-1111-1111-1111-111111111111",
            ["kind"] = "TimeOrSkills",
            ["title"] = "Bike repairs",
            ["description"] = "I can fix punctures.",
            ["place"] = "Cork"
        }, Alice, multipart: true);

        Assert.Equal(HttpStatusCode.OK, status);
        Assert.Contains("Say when you can help.", html);
        Assert.Contains("aria-invalid=\"true\"", FindControlTag(html, "availabilityDescription"));
        Assert.Contains("Bike repairs", FindControlTag(html, "title"));
        Assert.DoesNotContain("choose your photos again", html);
    }

    [Fact]
    public async Task Should_ShowAvailabilityInSearchAndDetailsWithoutBorrowingOrCollection()
    {
        using var api = new StubApi(HttpStatusCode.OK, Offer.Replace("\"isYours\":true", "\"isYours\":false"))
        {
            Others =
            {
                ["/api/v1/places"] = """["Cork"]""",
                ["/api/v1/listings/nearby"] = """
                    {"place":"Cork","listings":[{"id":"11111111-1111-1111-1111-111111111111","kind":"TimeOrSkills",
                     "title":"Bike repairs","area":"Cork","distanceKm":0,"photoId":null,"memberName":"Ally",
                     "availabilityDescription":"Weekends & evenings"}],"hasMore":false}
                    """
            }
        };
        await using WebApplicationFactory<CoopMarketWebEntryPoint> factory = CreateFactory(api);
        using HttpClient client = CreateClient(factory, "bob|api||Bob");
        const string search = "?place=Cork&radius=25&kind=TimeOrSkills";
        string results = await client.GetStringAsync("/listings" + search);
        Assert.Contains("GET /api/v1/listings/nearby?place=Cork&radiusKm=25&page=1&kind=TimeOrSkills", api.Requests);
        Assert.Contains("value=\"TimeOrSkills\" selected=\"selected\">Time or skills", results);
        Assert.Contains($"href=\"{ListingPath}{WebUtility.HtmlEncode(search)}\">Bike repairs", results);
        Assert.Contains("Weekends &amp; evenings", results);
        Assert.DoesNotContain($"{ListingPath}/photos/", results);

        string details = await client.GetStringAsync(ListingPath + search);
        Assert.Contains("Weekends &amp; evenings", details);
        Assert.Contains("I can fix punctures.", details);
        Assert.DoesNotContain("Pickup near", details);
        Assert.DoesNotContain("Ask to borrow", details);
        Assert.DoesNotContain("Ask for some", details);
        Assert.DoesNotContain("Withdraw offer", details);
        Assert.DoesNotContain(api.Requests, request => request.StartsWith("GET /api/v1/requests"));
    }

    [Fact]
    public async Task Should_LetTheOwnerEditOrWithdrawTimeOrSkills()
    {
        using var api = new StubApi(HttpStatusCode.OK, Offer)
        {
            Others = { ["/api/v1/places"] = """["Cork"]""" },
            Statuses = { [$"/api/v1{ListingPath}/availability"] = HttpStatusCode.NoContent }
        };
        await using WebApplicationFactory<CoopMarketWebEntryPoint> factory = CreateFactory(api);
        using HttpClient client = CreateClient(factory, Alice);
        string edit = await client.GetStringAsync(ListingPath + "/edit");
        Assert.Contains("value=\"Weekends &amp; evenings\"", FindControlTag(edit, "availabilityDescription"));
        Assert.DoesNotContain("Your photos", edit);

        string details = await client.GetStringAsync(ListingPath);
        Assert.Contains(">Withdraw offer</button>", details);
        Assert.Contains("name=\"isAvailable\" value=\"false\"", details);
        (HttpStatusCode status, _) = await PostFormAsync(api, ListingPath, ListingPath + "?handler=Availability",
            new() { ["isAvailable"] = "false" }, Alice);

        Assert.Equal(HttpStatusCode.Redirect, status);
        Assert.Contains($"PUT /api/v1{ListingPath}/availability {{\"isAvailable\":false}}", api.Requests);
    }
}
