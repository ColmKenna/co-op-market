using System.Net;
using System.Text.RegularExpressions;
using CoopMarket.Web;
using CoopMarket.Web.Services;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Time.Testing;

namespace CoopMarket.Platform.IntegrationTests;

public sealed partial class CoopMarketWebIntegrationTests
{
    private const string DefaultValidationAlert =
        "<div class=\"alert alert-error\" role=\"alert\">Correct the fields below and try again.</div>";

    private const string PhotoValidationAlert =
        "<div class=\"alert alert-error\" role=\"alert\">Nothing was sent yet. Correct the fields below, and choose your photos again.</div>";

    private static string ValidationErrorJson(string field, string message) =>
        $$$"""{"errors":{"{{{field}}}":["{{{message}}}"]}}""";

    [Theory]
    [InlineData("Text", "Say what happened.")]
    [InlineData("Photos", "Choose at most 3 photos.")]
    public async Task Should_EmitPhotoWarningAlert_When_ClaimDisputeValidationFails(string field, string message)
    {
        using var api = new StubApi(HttpStatusCode.OK, Claim)
        {
            Respond = request => request.Method == HttpMethod.Put &&
                request.RequestUri?.AbsolutePath.StartsWith("/api/v1/claims/88888888-8888-8888-8888-888888888888/statements/", StringComparison.Ordinal) == true
                ? JsonResponse(HttpStatusCode.BadRequest, ValidationErrorJson(field, message))
                : null
        };
        (HttpStatusCode status, string html) = await PostFormAsync(
            api,
            ClaimPath,
            ClaimPath + "?handler=Dispute",
            new Dictionary<string, string>
            {
                ["statementId"] = Guid.NewGuid().ToString(),
                ["text"] = ""
            },
            Alice,
            multipart: true);

        Assert.Equal(HttpStatusCode.OK, status);
        Assert.Contains(PhotoValidationAlert, html);
        Assert.Single(Regex.Matches(html, "role=\"alert\""));
        Assert.Contains("<details open=\"open\">", html);
    }

    [Theory]
    [InlineData("Answer", false, "Answer", "Write your answer.")]
    [InlineData("Change", true, "Wanted", "Say what would put it right.")]
    public async Task Should_EmitDefaultValidationAlertWithoutPhotoWarning_When_ClaimAnswerOrChangeValidationFails(
        string handler, bool isYours, string field, string message)
    {
        const string questionId = "77777777-7777-7777-7777-777777777777";
        string question = $$"""{"id":"{{questionId}}","isForYou":true,"text":"Since when?","askedAtUtc":"2026-07-03T10:00:00+00:00","answerByUtc":"2026-07-10T10:00:00+00:00","answer":null}""";
        string claim = Claim
            .Replace("\"isYours\":false,\"memberName\"", $"\"isYours\":{Json(isYours)},\"memberName\"")
            .Replace("\"Waiting\"", $"\"Disputed\",\"questions\":[{question}]");
        using var api = new StubApi(HttpStatusCode.OK, claim)
        {
            Respond = request => request.Method == HttpMethod.Put &&
                (request.RequestUri?.AbsolutePath.Contains("/answers/", StringComparison.Ordinal) == true ||
                 request.RequestUri?.AbsolutePath.EndsWith("/wanted", StringComparison.Ordinal) == true)
                ? JsonResponse(HttpStatusCode.BadRequest, ValidationErrorJson(field, message))
                : null
        };
        Dictionary<string, string> fields = handler == "Answer"
            ? new Dictionary<string, string> { ["questionId"] = questionId, ["answer"] = "" }
            : new Dictionary<string, string> { ["wanted"] = "" };

        (HttpStatusCode status, string html) = await PostFormAsync(
            api,
            ClaimPath,
            $"{ClaimPath}?handler={handler}",
            fields,
            Alice);

        Assert.Equal(HttpStatusCode.OK, status);
        Assert.Contains(DefaultValidationAlert, html);
        Assert.DoesNotContain("choose your photos again", html);
        Assert.Single(Regex.Matches(html, "role=\"alert\""));
    }

    [Fact]
    public async Task Should_EmitDefaultValidationAlert_When_ReportNewValidationFails()
    {
        string getPath = $"/reports/new?type=Listing&about={CaseId}";
        using var api = new StubApi(HttpStatusCode.OK, Profile)
        {
            Respond = request => request.Method == HttpMethod.Put &&
                request.RequestUri?.AbsolutePath.StartsWith("/api/v1/reports/", StringComparison.Ordinal) == true
                ? JsonResponse(HttpStatusCode.BadRequest, """{"errors":{"Details":["Say what happened."]}}""")
                : null
        };
        (HttpStatusCode status, string html) = await PostFormAsync(
            api,
            getPath,
            "/reports/new",
            new Dictionary<string, string>
            {
                ["id"] = Guid.NewGuid().ToString(),
                ["type"] = "Listing",
                ["about"] = CaseId,
                ["reason"] = "Unsafe",
                ["details"] = ""
            },
            Alice);

        Assert.Equal(HttpStatusCode.OK, status);
        Assert.Contains(DefaultValidationAlert, html);
        Assert.Single(Regex.Matches(html, "role=\"alert\""));
    }

    [Theory]
    [InlineData("Close", null, "/closing", "Outcome", "Choose what to do.")]
    [InlineData("Decline", "Escalated", "/review", "Note", "Say why not.")]
    public async Task Should_EmitDefaultValidationAlert_When_ModerationCaseValidationFails(
        string handler, string? outcome, string apiSuffix, string field, string message)
    {
        string reported = outcome is null
            ? Case
            : Case.Replace("\"outcome\":null,\"closedAtUtc\":null", $"\"outcome\":\"{outcome}\",\"closedAtUtc\":\"2020-07-03T10:00:00+00:00\"");
        using var api = new StubApi(
            HttpStatusCode.OK,
            $$"""{"case":{{reported}},"description":"Six metres","note":null,"review":null,"reviewNote":null,"earlierCases":0,"events":[]}""")
        {
            Others =
            {
                ["/api/v1/me"] = """{"sub":"alice","roles":["SysAdmin"]}"""
            },
            Respond = request => request.Method == HttpMethod.Post &&
                request.RequestUri?.AbsolutePath.EndsWith(apiSuffix, StringComparison.Ordinal) == true
                ? JsonResponse(HttpStatusCode.BadRequest, ValidationErrorJson(field, message))
                : null
        };
        Dictionary<string, string> fields = handler == "Close"
            ? new Dictionary<string, string> { ["reportCount"] = "2", ["outcome"] = "", ["note"] = "" }
            : new Dictionary<string, string> { ["note"] = "" };

        (HttpStatusCode status, string html) = await PostFormAsync(
            api,
            $"/moderation/{CaseId}",
            $"/moderation/{CaseId}?handler={handler}",
            fields,
            Alice);

        Assert.Equal(HttpStatusCode.OK, status);
        Assert.Contains(DefaultValidationAlert, html);
        Assert.Single(Regex.Matches(html, "role=\"alert\""));
    }

    [Theory]
    [InlineData("Ask", "PUT", "/questions/", "Text", "Write your question.")]
    [InlineData("Decide", "POST", "/decision", "Reason", "Explain your decision.")]
    public async Task Should_EmitDefaultValidationAlert_When_ModerationClaimValidationFails(
        string handler, string method, string apiSegment, string field, string message)
    {
        using var api = new StubApi(HttpStatusCode.OK, ClaimCase)
        {
            Respond = request => request.Method.Method == method &&
                request.RequestUri?.AbsolutePath.Contains(apiSegment, StringComparison.Ordinal) == true
                ? JsonResponse(HttpStatusCode.BadRequest, ValidationErrorJson(field, message))
                : null
        };
        Dictionary<string, string> fields = handler == "Ask"
            ? new Dictionary<string, string> { ["questionId"] = Guid.NewGuid().ToString(), ["of"] = "Owner", ["text"] = "" }
            : new Dictionary<string, string> { ["steps"] = "1", ["decision"] = "Nobody", ["reason"] = "" };

        (HttpStatusCode status, string html) = await PostFormAsync(
            api,
            "/moderation" + ClaimPath,
            $"/moderation{ClaimPath}?handler={handler}",
            fields,
            "mod|api");

        Assert.Equal(HttpStatusCode.OK, status);
        Assert.Contains(DefaultValidationAlert, html);
        Assert.Single(Regex.Matches(html, "role=\"alert\""));
    }

    [Fact]
    public async Task Should_EmitDefaultValidationAlert_When_MemberSuspensionValidationFails()
    {
        const string path = "/members/0b7f3c52-8c11-4f0a-9d43-6a1f0c2e5b77/suspension";
        using var api = new StubApi(
            HttpStatusCode.OK,
            """{"memberName":"Ally","isYou":false,"suspensions":[]}""")
        {
            Respond = request => request.Method == HttpMethod.Put &&
                request.RequestUri?.AbsolutePath.StartsWith("/api/v1/suspensions/", StringComparison.Ordinal) == true
                ? JsonResponse(HttpStatusCode.BadRequest, """{"errors":{"Reason":["Say why you are suspending them."]}}""")
                : null
        };
        (HttpStatusCode status, string html) = await PostFormAsync(
            api,
            path,
            path + "?handler=Suspend",
            new Dictionary<string, string>
            {
                ["suspension"] = Guid.NewGuid().ToString(),
                ["reason"] = ""
            },
            Alice);

        Assert.Equal(HttpStatusCode.OK, status);
        Assert.Contains(DefaultValidationAlert, html);
        Assert.Single(Regex.Matches(html, "role=\"alert\""));
    }

    [Fact]
    public async Task Should_EmitDefaultValidationAlert_When_VerificationDecisionValidationFails()
    {
        string path = $"/verifications/{VerificationId}";
        using var api = new StubApi(
            HttpStatusCode.OK,
            $$"""{"id":"{{VerificationId}}","memberId":"{{VerificationId}}","memberName":"Ally","fullName":"Alice","kind":"Identity","place":"Cork, Co. Cork","hasMoved":false,"isNewAddress":false,"sentAtUtc":"2027-03-01T10:00:00+00:00","status":"Pending","decidedAtUtc":null,"reason":null,"pictureIds":["{{VerificationId}}"]}""")
        {
            Respond = request => request.Method == HttpMethod.Post &&
                request.RequestUri?.AbsolutePath == $"/api/v1/verifications/{VerificationId}/decision"
                ? JsonResponse(HttpStatusCode.BadRequest, """{"errors":{"Reason":["Say what to send instead."]}}""")
                : null
        };
        (HttpStatusCode status, string html) = await PostFormAsync(
            api,
            path,
            path + "?handler=Reject",
            new Dictionary<string, string> { ["reason"] = "" },
            Alice);

        Assert.Equal(HttpStatusCode.OK, status);
        Assert.Contains(DefaultValidationAlert, html);
        Assert.Single(Regex.Matches(html, "role=\"alert\""));
    }

    [Fact]
    public async Task Should_EmitPhotoWarningAlertViaSharedPartial_When_NewClaimValidationFails()
    {
        const string loanId = "33333333-3333-3333-3333-333333333333";
        string path = $"/claims/new/{loanId}";
        using var api = new StubApi(HttpStatusCode.OK, Request)
        {
            Others =
            {
                [$"/api/v1/exchanges/{loanId}"] = """{"status":"OnLoan","isOpen":true,"possibleClaims":["Damaged"],"messages":[]}""",
                ["/api/v1/loans"] = "[]",
                [SuspensionAddress] = """{"current":null}"""
            },
            Respond = request => request.Method == HttpMethod.Put &&
                request.RequestUri?.AbsolutePath.StartsWith($"/api/v1/exchanges/{loanId}/claims/", StringComparison.Ordinal) == true
                ? JsonResponse(HttpStatusCode.BadRequest, """{"errors":{"Text":["Tell us what happened."]}}""")
                : null
        };
        (HttpStatusCode status, string html) = await PostFormAsync(
            api,
            path,
            path,
            new Dictionary<string, string>
            {
                ["id"] = Guid.NewGuid().ToString(),
                ["kind"] = "Damaged",
                ["text"] = "",
                ["wanted"] = "Repair it"
            },
            Alice,
            multipart: true);

        Assert.Equal(HttpStatusCode.OK, status);
        Assert.Contains(PhotoValidationAlert, html);
        Assert.Single(Regex.Matches(html, "role=\"alert\""));
    }

    [Fact]
    public async Task Should_EmitPhotoWarningAlertViaSharedPartial_When_MemberVerifyValidationFails()
    {
        using var api = new StubApi(HttpStatusCode.OK, Profile)
        {
            Others =
            {
                ["/api/v1/members/me/verifications"] = """{"area":"Cork","summary":null,"latest":null}""",
                ["/api/v1/loans"] = "[]",
                [SuspensionAddress] = """{"current":null}"""
            },
            Respond = request => request.Method == HttpMethod.Put &&
                request.RequestUri?.AbsolutePath.StartsWith("/api/v1/members/me/verifications/", StringComparison.Ordinal) == true
                ? JsonResponse(HttpStatusCode.BadRequest, """{"errors":{"Photos":["Add at least one photo."]}}""")
                : null
        };
        (HttpStatusCode status, string html) = await PostFormAsync(
            api,
            "/members/verify",
            "/members/verify",
            new Dictionary<string, string>
            {
                ["id"] = Guid.NewGuid().ToString(),
                ["kind"] = "Identity"
            },
            Alice,
            multipart: true);

        Assert.Equal(HttpStatusCode.OK, status);
        Assert.Contains(PhotoValidationAlert, html);
        Assert.Single(Regex.Matches(html, "role=\"alert\""));
    }

    [Fact]
    public void Should_RenderValidationAlertInEveryRazorPageThatCallsModelStateAddErrors()
    {
        DirectoryInfo? root = new(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, "CoopMarket.slnx")))
            root = root.Parent;

        Assert.NotNull(root);
        string pagesRoot = Path.Combine(root.FullName, "src", "CoopMarket.Web", "Pages");
        string[] pageModels = Directory.GetFiles(pagesRoot, "*.cshtml.cs", SearchOption.AllDirectories);
        Assert.NotEmpty(pageModels);

        List<string> missing = [];
        int checkedCount = 0;
        foreach (string modelFile in pageModels)
        {
            string code = File.ReadAllText(modelFile);
            if (!code.Contains("ModelState.AddErrors(", StringComparison.Ordinal))
                continue;

            checkedCount++;
            string viewFile = modelFile[..^3];
            Assert.True(File.Exists(viewFile), $"Expected Razor view paired with {modelFile}");
            string view = File.ReadAllText(viewFile);
            bool hasSharedPartial = view.Contains("_ValidationAlert", StringComparison.Ordinal);
            bool hasAlertValidationSummary =
                view.Contains("asp-validation-summary=", StringComparison.Ordinal) &&
                view.Contains("role=\"alert\"", StringComparison.Ordinal);

            if (!hasSharedPartial && !hasAlertValidationSummary)
                missing.Add(Path.GetRelativePath(root.FullName, viewFile));
        }

        Assert.True(checkedCount > 0, "Expected at least one Razor Page model calling ModelState.AddErrors.");
        Assert.Empty(missing);
    }
}
