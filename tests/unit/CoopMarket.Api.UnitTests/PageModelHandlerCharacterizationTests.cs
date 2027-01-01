using System.Net;
using System.Security.Claims;
using System.Text;
using CoopMarket.Web.Pages.Commerce;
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
using ListingsIndexModel = CoopMarket.Web.Pages.Listings.IndexModel;
using RequestDetailsModel = CoopMarket.Web.Pages.Requests.DetailsModel;

namespace CoopMarket.Api.UnitTests;

public sealed class PageModelHandlerCharacterizationTests
{
    private static readonly Guid MemberId = Guid.Parse("11111111-1111-1111-1111-111111111111");
    private static readonly Guid RequestId = Guid.Parse("22222222-2222-2222-2222-222222222222");
    private static readonly Guid ListingId = Guid.Parse("33333333-3333-3333-3333-333333333333");
    private static readonly Guid AffiliationId = Guid.Parse("44444444-4444-4444-4444-444444444444");
    private static readonly Guid BusinessId = Guid.Parse("55555555-5555-5555-5555-555555555555");

    private static readonly string OwnMemberJson =
        $$"""{"id":"{{MemberId}}","displayName":"Ally","joinedAtUtc":"2026-01-01T00:00:00Z","area":"Cork","isYou":true,"distanceKm":null}""";

    private static readonly string OtherMemberJson =
        $$"""{"id":"{{MemberId}}","displayName":"Bri","joinedAtUtc":"2026-01-01T00:00:00Z","area":"Cork","isYou":false,"distanceKm":null}""";

    private static readonly string EmptyListingsJson = """{"listings":[],"hasMore":false}""";
    private static readonly string EmptyProjectsJson = """{"projects":[],"hasMore":false}""";
    private static readonly string EmptyReviewsJson = """{"summary":null,"reviews":[],"hasMore":false}""";
    private static readonly string EmptyRatingsJson = """{"summary":null,"ratings":[],"hasMore":false}""";
    private static readonly string OwnVerificationJson = """{"summary":null,"area":"Cork","latest":null}""";
    private static readonly string AreaPromptFalseJson = """{"show":false}""";
    private static readonly string WholesalerAffiliationsJson = """{"businessId":null,"businessName":null,"isBusinessComplete":false,"pending":[],"active":[]}""";
    private static readonly string WholesalerSearchJson = """{"wholesalers":[],"hasMore":false}""";
    private static readonly string SalespersonAffiliationsJson = """{"active":[],"pending":[]}""";

    // --- Members/Profile ---

    [Fact]
    public async Task Should_PopulateCommerceAndActiveRole_When_ProfileLoadsOwnMember()
    {
        using var handler = new StubHandler(request => request.RequestUri!.AbsolutePath switch
        {
            var p when p == $"/api/v1/members/{MemberId}" => JsonResponse(OwnMemberJson),
            "/api/v1/listings" => JsonResponse(EmptyListingsJson),
            "/api/v1/projects" => JsonResponse(EmptyProjectsJson),
            var p when p == $"/api/v1/members/{MemberId}/reviews" => JsonResponse(EmptyReviewsJson),
            var p when p == $"/api/v1/members/{MemberId}/buyer-ratings" => JsonResponse(EmptyRatingsJson),
            "/api/v1/members/me/verifications" => JsonResponse(OwnVerificationJson),
            "/api/v1/commerce/me" => JsonResponse("""{"roles":["Wholesaler","Customer"],"defaultRole":"Wholesaler","needsBusinessProfile":true,"business":null}"""),
            _ => throw new InvalidOperationException($"Unexpected path: {request.RequestUri}")
        });

        ProfileModel model = AttachContext(CreateProfileModel(handler), nickname: "Ally");
        await model.OnGetAsync(MemberId, CancellationToken.None);

        Assert.NotNull(model.Member);
        Assert.NotNull(model.Commerce);
        Assert.Equal(CommerceRole.Wholesaler, model.ActiveRole);
        Assert.NotNull(model.OwnVerification);
        Assert.False(model.AskForLocation);
        Assert.False(model.ApiFailed);
    }

    [Fact]
    public async Task Should_HandleVouchOutcomes_When_ProfilePostsMutation()
    {
        using var conflictHandler = new StubHandler(request => request.RequestUri!.AbsolutePath switch
        {
            var p when p == $"/api/v1/members/{MemberId}/vouch" => new HttpResponseMessage(HttpStatusCode.Conflict),
            var p when p == $"/api/v1/members/{MemberId}" => JsonResponse(OtherMemberJson),
            "/api/v1/listings" => JsonResponse(EmptyListingsJson),
            "/api/v1/projects" => JsonResponse(EmptyProjectsJson),
            var p when p == $"/api/v1/members/{MemberId}/reviews" => JsonResponse(EmptyReviewsJson),
            var p when p == $"/api/v1/members/{MemberId}/buyer-ratings" => JsonResponse(EmptyRatingsJson),
            "/api/v1/members/me/area-prompt" => JsonResponse(AreaPromptFalseJson),
            _ => throw new InvalidOperationException($"Unexpected path: {request.RequestUri}")
        });
        ProfileModel conflictModel = AttachContext(CreateProfileModel(conflictHandler), nickname: "Ally");
        Assert.IsType<PageResult>(await conflictModel.OnPostVouchAsync(MemberId, CancellationToken.None));
        Assert.True(conflictModel.CannotVouch);
        Assert.False(conflictModel.ChangeFailed);

        using var forbiddenHandler = new StubHandler(_ => new HttpResponseMessage(HttpStatusCode.Forbidden));
        ProfileModel forbiddenModel = AttachContext(CreateProfileModel(forbiddenHandler), nickname: "Ally");
        RedirectToPageResult denied = Assert.IsType<RedirectToPageResult>(await forbiddenModel.OnPostVouchAsync(MemberId, CancellationToken.None));
        Assert.Equal("/Account/AccessDenied", denied.PageName);

        using var errorHandler = new StubHandler(request => request.RequestUri!.AbsolutePath switch
        {
            var p when p == $"/api/v1/members/{MemberId}/vouch" => new HttpResponseMessage(HttpStatusCode.ServiceUnavailable),
            var p when p == $"/api/v1/members/{MemberId}" => JsonResponse(OtherMemberJson),
            "/api/v1/listings" => JsonResponse(EmptyListingsJson),
            "/api/v1/projects" => JsonResponse(EmptyProjectsJson),
            var p when p == $"/api/v1/members/{MemberId}/reviews" => JsonResponse(EmptyReviewsJson),
            var p when p == $"/api/v1/members/{MemberId}/buyer-ratings" => JsonResponse(EmptyRatingsJson),
            "/api/v1/members/me/area-prompt" => JsonResponse(AreaPromptFalseJson),
            _ => throw new InvalidOperationException($"Unexpected path: {request.RequestUri}")
        });
        ProfileModel errorModel = AttachContext(CreateProfileModel(errorHandler), nickname: "Ally");
        Assert.IsType<PageResult>(await errorModel.OnPostVouchAsync(MemberId, CancellationToken.None));
        Assert.False(errorModel.CannotVouch);
        Assert.True(errorModel.ChangeFailed);
    }

    // --- Commerce/Roles ---

    [Fact]
    public async Task Should_RedirectToBusiness_When_RolesNeedIncompleteBusinessProfile()
    {
        using var handler = new StubHandler(_ => JsonResponse(
            """{"roles":["Wholesaler"],"defaultRole":"Wholesaler","needsBusinessProfile":true,"business":null}"""));
        RolesModel model = AttachContext(CreateRolesModel(handler), nickname: "Ally", sub: "acct-1");
        model.ConfirmPermanentRoles = true;
        model.SelectedRoles = [CommerceRole.Wholesaler];

        RedirectToPageResult redirect = Assert.IsType<RedirectToPageResult>(await model.OnPostAsync(CancellationToken.None));

        Assert.Equal("/Commerce/Business", redirect.PageName);
        Assert.Equal(
            "Your marketplace roles are saved. Complete your business profile when you're ready so buyers can find you.",
            model.TempData["StatusMessage"]);
    }

    [Fact]
    public async Task Should_RedirectToIndex_When_CustomerIsOnlySavedRole()
    {
        using var handler = new StubHandler(_ => JsonResponse(
            """{"roles":["Customer"],"defaultRole":"Customer","needsBusinessProfile":false,"business":null}"""));
        RolesModel model = AttachContext(CreateRolesModel(handler), nickname: "Ally", sub: "acct-1");
        model.ConfirmPermanentRoles = true;
        model.SelectedRoles = [CommerceRole.Customer];

        RedirectToPageResult redirect = Assert.IsType<RedirectToPageResult>(await model.OnPostAsync(CancellationToken.None));

        Assert.Equal("/Index", redirect.PageName);
        Assert.Equal("Your marketplace roles are saved.", model.TempData["StatusMessage"]);
    }

    [Fact]
    public async Task Should_RedirectToSelfWithSalespersonMessage_When_SalespersonWithoutBusinessProfile()
    {
        using var handler = new StubHandler(_ => JsonResponse(
            """{"roles":["Salesperson","Customer"],"defaultRole":"Salesperson","needsBusinessProfile":false,"business":null}"""));
        RolesModel model = AttachContext(CreateRolesModel(handler), nickname: "Ally", sub: "acct-1");
        model.ConfirmPermanentRoles = true;
        model.SelectedRoles = [CommerceRole.Salesperson, CommerceRole.Customer];

        RedirectToPageResult redirect = Assert.IsType<RedirectToPageResult>(await model.OnPostAsync(CancellationToken.None));

        Assert.Null(redirect.PageName);
        Assert.Equal(
            "Your marketplace roles are saved. As a salesperson, you only need your name — no business profile or VAT number is required.",
            model.TempData["StatusMessage"]);
    }

    [Fact]
    public async Task Should_RedirectToSelfWithStandardMessage_When_BusinessProfileAlreadyComplete()
    {
        using var handler = new StubHandler(_ => JsonResponse(
            $$$"""{"roles":["Wholesaler"],"defaultRole":"Wholesaler","needsBusinessProfile":true,"business":{"id":"{{{BusinessId}}}","name":"Co-op","contactEmail":"a@b.ie","isNotVatRegistered":true,"vatNumber":null,"addressLine1":"1 Main","addressLine2":null,"place":"Cork","postcode":null,"isComplete":true,"missingFields":[],"createdAtUtc":"2026-01-01T00:00:00Z","updatedAtUtc":"2026-01-01T00:00:00Z"}}"""));
        RolesModel model = AttachContext(CreateRolesModel(handler), nickname: "Ally", sub: "acct-1");
        model.ConfirmPermanentRoles = true;
        model.SelectedRoles = [CommerceRole.Wholesaler];

        RedirectToPageResult redirect = Assert.IsType<RedirectToPageResult>(await model.OnPostAsync(CancellationToken.None));

        Assert.Null(redirect.PageName);
        Assert.Equal("Your marketplace roles are saved.", model.TempData["StatusMessage"]);
    }

    [Fact]
    public async Task Should_RemapValidationErrorsAndHandleForbiddenAndApiFailure_When_RolesPostFails()
    {
        using var validationHandler = new StubHandler(request => request.RequestUri!.AbsolutePath switch
        {
            "/api/v1/commerce/me/roles" => new HttpResponseMessage(HttpStatusCode.BadRequest)
            {
                Content = new StringContent(
                    """{"errors":{"roles":["Pick at least one role."],"defaultRole":["Default must be selected."],"other":["Other error."]}}""",
                    Encoding.UTF8, "application/json")
            },
            "/api/v1/commerce/me" => JsonResponse("""{"roles":["Customer"],"defaultRole":"Customer","needsBusinessProfile":false,"business":null}"""),
            _ => throw new InvalidOperationException($"Unexpected path: {request.RequestUri}")
        });
        RolesModel validationModel = AttachContext(CreateRolesModel(validationHandler), nickname: "Ally");
        Assert.IsType<PageResult>(await validationModel.OnPostAsync(CancellationToken.None));
        Assert.False(validationModel.ApiFailed);
        Assert.Contains("Pick at least one role.", validationModel.ModelState[nameof(RolesModel.SelectedRoles)]!.Errors.Select(e => e.ErrorMessage));
        Assert.Contains("Default must be selected.", validationModel.ModelState[nameof(RolesModel.DefaultRole)]!.Errors.Select(e => e.ErrorMessage));
        Assert.Contains("Other error.", validationModel.ModelState["other"]!.Errors.Select(e => e.ErrorMessage));

        using var forbiddenHandler = new StubHandler(request => request.RequestUri!.AbsolutePath switch
        {
            "/api/v1/commerce/me" => JsonResponse("""{"roles":["Customer"],"defaultRole":"Customer","needsBusinessProfile":false,"business":null}"""),
            "/api/v1/commerce/me/roles" => new HttpResponseMessage(HttpStatusCode.Forbidden),
            _ => throw new InvalidOperationException($"Unexpected path: {request.RequestUri}")
        });
        RolesModel forbiddenModel = AttachContext(CreateRolesModel(forbiddenHandler), nickname: "Ally");
        RedirectToPageResult denied = Assert.IsType<RedirectToPageResult>(await forbiddenModel.OnPostAsync(CancellationToken.None));
        Assert.Equal("/Account/AccessDenied", denied.PageName);

        using var serverErrorHandler = new StubHandler(request => request.RequestUri!.AbsolutePath switch
        {
            "/api/v1/commerce/me/roles" => new HttpResponseMessage(HttpStatusCode.ServiceUnavailable),
            "/api/v1/commerce/me" => JsonResponse("""{"roles":["Customer"],"defaultRole":"Customer","needsBusinessProfile":false,"business":null}"""),
            _ => throw new InvalidOperationException($"Unexpected path: {request.RequestUri}")
        });
        RolesModel errorModel = AttachContext(CreateRolesModel(serverErrorHandler), nickname: "Ally");
        Assert.IsType<PageResult>(await errorModel.OnPostAsync(CancellationToken.None));
        Assert.True(errorModel.ApiFailed);
    }

    // --- Commerce/Affiliations ---

    [Fact]
    public async Task Should_RedirectToIndex_When_AffiliationsGetHasNoNickname()
    {
        using var handler = new StubHandler(_ => throw new InvalidOperationException("Should not call API"));
        AffiliationsModel model = AttachContext(new AffiliationsModel(CreateApiClient(handler)));

        RedirectToPageResult redirect = Assert.IsType<RedirectToPageResult>(await model.OnGetAsync(CancellationToken.None));
        Assert.Equal("/Index", redirect.PageName);
    }

    [Fact]
    public async Task Should_MapMutationOutcomes_When_AffiliationsPosts()
    {
        using var okHandler = new StubHandler(_ => new HttpResponseMessage(HttpStatusCode.NoContent));
        AffiliationsModel okModel = AttachContext(new AffiliationsModel(CreateApiClient(okHandler)), nickname: "Ally");
        Assert.IsType<RedirectToPageResult>(await okModel.OnPostAcceptAsync(AffiliationId, false, CancellationToken.None));
        Assert.Equal("Affiliation request accepted.", okModel.TempData["StatusMessage"]);

        AffiliationsModel declineModel = AttachContext(new AffiliationsModel(CreateApiClient(okHandler)), nickname: "Ally");
        Assert.IsType<RedirectToPageResult>(await declineModel.OnPostDeclineAsync(AffiliationId, false, CancellationToken.None));
        Assert.Equal("Affiliation request declined.", declineModel.TempData["StatusMessage"]);

        AffiliationsModel homeModel = AttachContext(new AffiliationsModel(CreateApiClient(okHandler)), nickname: "Ally");
        Assert.Equal("/Index", Assert.IsType<RedirectToPageResult>(
            await homeModel.OnPostAcceptAsync(AffiliationId, true, CancellationToken.None)).PageName);

        AffiliationsModel endModel = AttachContext(new AffiliationsModel(CreateApiClient(okHandler)), nickname: "Ally");
        Assert.IsType<RedirectToPageResult>(await endModel.OnPostEndAsync(AffiliationId, CancellationToken.None));
        Assert.Equal("Affiliation ended.", endModel.TempData["StatusMessage"]);

        using var forbiddenHandler = new StubHandler(_ => new HttpResponseMessage(HttpStatusCode.Forbidden));
        AffiliationsModel forbiddenModel = AttachContext(new AffiliationsModel(CreateApiClient(forbiddenHandler)), nickname: "Ally");
        RedirectToPageResult denied = Assert.IsType<RedirectToPageResult>(await forbiddenModel.OnPostEndAsync(AffiliationId, CancellationToken.None));
        Assert.Equal("/Account/AccessDenied", denied.PageName);

        RedirectToPageResult deniedAtHome = Assert.IsType<RedirectToPageResult>(
            await forbiddenModel.OnPostDeclineAsync(AffiliationId, true, CancellationToken.None));
        Assert.Equal("/Account/AccessDenied", deniedAtHome.PageName);

        foreach (HttpStatusCode status in new[] { HttpStatusCode.Conflict, HttpStatusCode.NotFound })
        {
            using var staleHandler = new StubHandler(_ => new HttpResponseMessage(status));
            AffiliationsModel staleModel = AttachContext(new AffiliationsModel(CreateApiClient(staleHandler)), nickname: "Ally");
            Assert.IsType<RedirectToPageResult>(await staleModel.OnPostAcceptAsync(AffiliationId, false, CancellationToken.None));
            Assert.Equal("That affiliation has already changed.", staleModel.TempData["ErrorMessage"]);
        }

        using var failHandler = new StubHandler(request => request.RequestUri!.AbsolutePath switch
        {
            var p when p.EndsWith("/ending", StringComparison.Ordinal) => new HttpResponseMessage(HttpStatusCode.ServiceUnavailable),
            "/api/v1/commerce/me/affiliations" => JsonResponse(WholesalerAffiliationsJson),
            _ => throw new InvalidOperationException($"Unexpected path: {request.RequestUri}")
        });
        AffiliationsModel failModel = AttachContext(new AffiliationsModel(CreateApiClient(failHandler)), nickname: "Ally");
        Assert.IsType<PageResult>(await failModel.OnPostEndAsync(AffiliationId, CancellationToken.None));
        Assert.True(failModel.ApiFailed);
        Assert.NotNull(failModel.Affiliations);
    }

    // --- Commerce/Wholesalers ---

    [Fact]
    public async Task Should_HandleRequestAndEndOutcomes_When_WholesalersPosts()
    {
        using var okHandler = new StubHandler(_ => new HttpResponseMessage(HttpStatusCode.NoContent));
        WholesalersModel okReq = AttachContext(new WholesalersModel(CreateApiClient(okHandler)), nickname: "Ally");
        RedirectToPageResult reqRedirect = Assert.IsType<RedirectToPageResult>(
            await okReq.OnPostRequestAsync(new AffiliationRequestForm(Guid.Empty, BusinessId, "Hi", "Cork", 0), CancellationToken.None));
        Assert.Equal("Affiliation request sent.", okReq.TempData["StatusMessage"]);
        Assert.Equal("Cork", reqRedirect.RouteValues!["query"]);
        Assert.Equal(1, reqRedirect.RouteValues["pageNumber"]);

        using var conflictHandler = new StubHandler(_ => new HttpResponseMessage(HttpStatusCode.Conflict));
        WholesalersModel conflictReq = AttachContext(new WholesalersModel(CreateApiClient(conflictHandler)), nickname: "Ally");
        Assert.IsType<RedirectToPageResult>(await conflictReq.OnPostRequestAsync(new AffiliationRequestForm(AffiliationId, BusinessId, null, "Cork", 2), CancellationToken.None));
        Assert.Equal("You already have a waiting request or an active affiliation with this wholesaler.", conflictReq.TempData["ErrorMessage"]);

        using var notFoundHandler = new StubHandler(_ => new HttpResponseMessage(HttpStatusCode.NotFound));
        WholesalersModel notFoundReq = AttachContext(new WholesalersModel(CreateApiClient(notFoundHandler)), nickname: "Ally");
        Assert.IsType<RedirectToPageResult>(await notFoundReq.OnPostRequestAsync(new AffiliationRequestForm(AffiliationId, BusinessId, null, "Cork", 2), CancellationToken.None));
        Assert.Equal("That wholesaler is no longer available.", notFoundReq.TempData["ErrorMessage"]);

        using var badRequestHandler = new StubHandler(request => request.RequestUri!.AbsolutePath switch
        {
            var p when p.StartsWith("/api/v1/commerce/affiliations/", StringComparison.Ordinal) => new HttpResponseMessage(HttpStatusCode.BadRequest)
            {
                Content = new StringContent("""{"errors":{"note":["Note is too long."]}}""", Encoding.UTF8, "application/json")
            },
            "/api/v1/commerce/wholesalers" => JsonResponse(WholesalerSearchJson),
            "/api/v1/commerce/me/wholesalers" => JsonResponse(SalespersonAffiliationsJson),
            "/api/v1/commerce/me/territories" => JsonResponse("""{"items":[]}"""),
            _ => throw new InvalidOperationException($"Unexpected path: {request.RequestUri}")
        });
        WholesalersModel badReq = AttachContext(new WholesalersModel(CreateApiClient(badRequestHandler)), nickname: "Ally");
        Assert.IsType<PageResult>(await badReq.OnPostRequestAsync(new AffiliationRequestForm(AffiliationId, BusinessId, "x", "Cork", 3), CancellationToken.None));
        Assert.False(badReq.ApiFailed);
        Assert.Equal("Cork", badReq.Query);
        Assert.Equal(3, badReq.PageNumber);
        Assert.True(badReq.ModelState.ContainsKey(WholesalersModel.NoteErrorKey(BusinessId)));
        Assert.Equal(BusinessId, badReq.FailedBusinessId);
        Assert.Equal("x", badReq.FailedNote);

        using var endStaleHandler = new StubHandler(_ => new HttpResponseMessage(HttpStatusCode.Conflict));
        WholesalersModel endStale = AttachContext(new WholesalersModel(CreateApiClient(endStaleHandler)), nickname: "Ally");
        Assert.IsType<RedirectToPageResult>(await endStale.OnPostEndAsync(AffiliationId, "Cork", 2, CancellationToken.None));
        Assert.Equal("That affiliation has already changed.", endStale.TempData["ErrorMessage"]);

        using var endFailHandler = new StubHandler(request => request.RequestUri!.AbsolutePath switch
        {
            var p when p.EndsWith("/ending", StringComparison.Ordinal) => new HttpResponseMessage(HttpStatusCode.ServiceUnavailable),
            "/api/v1/commerce/wholesalers" => JsonResponse(WholesalerSearchJson),
            "/api/v1/commerce/me/wholesalers" => JsonResponse(SalespersonAffiliationsJson),
            "/api/v1/commerce/me/territories" => JsonResponse("""{"items":[]}"""),
            _ => throw new InvalidOperationException($"Unexpected path: {request.RequestUri}")
        });
        WholesalersModel endFail = AttachContext(new WholesalersModel(CreateApiClient(endFailHandler)), nickname: "Ally");
        Assert.IsType<PageResult>(await endFail.OnPostEndAsync(AffiliationId, "Cork", 9999, CancellationToken.None));
        Assert.True(endFail.ApiFailed);
        Assert.Equal(1000, endFail.PageNumber);
    }

    [Fact]
    public async Task Should_RouteNoteErrorToSummary_When_WholesalersRequestHasEmptyBusinessId()
    {
        using var handler = new StubHandler(request => request.RequestUri!.AbsolutePath switch
        {
            var p when p.StartsWith("/api/v1/commerce/affiliations/", StringComparison.Ordinal) => new HttpResponseMessage(HttpStatusCode.BadRequest)
            {
                Content = new StringContent("""{"errors":{"note":["Note is too long."]}}""", Encoding.UTF8, "application/json")
            },
            "/api/v1/commerce/wholesalers" => JsonResponse(WholesalerSearchJson),
            "/api/v1/commerce/me/wholesalers" => JsonResponse(SalespersonAffiliationsJson),
            "/api/v1/commerce/me/territories" => JsonResponse("""{"items":[]}"""),
            _ => throw new InvalidOperationException($"Unexpected path: {request.RequestUri}")
        });
        WholesalersModel model = AttachContext(new WholesalersModel(CreateApiClient(handler)), nickname: "Ally");

        Assert.IsType<PageResult>(await model.OnPostRequestAsync(new AffiliationRequestForm(AffiliationId, Guid.Empty, "too long", "Cork", 2), CancellationToken.None));

        Assert.False(model.ApiFailed);
        Assert.Equal("Note is too long.", model.SummaryErrorMessage);
        Assert.Null(model.FailedBusinessId);
        Assert.Null(model.FailedNote);
    }

    [Fact]
    public async Task Should_RouteBusinessIdErrorToSummary_When_WholesalersRequestReturnsBusinessIdError()
    {
        using var handler = new StubHandler(request => request.RequestUri!.AbsolutePath switch
        {
            var p when p.StartsWith("/api/v1/commerce/affiliations/", StringComparison.Ordinal) => new HttpResponseMessage(HttpStatusCode.BadRequest)
            {
                Content = new StringContent("""{"errors":{"businessId":["Choose a wholesaler."]}}""", Encoding.UTF8, "application/json")
            },
            "/api/v1/commerce/wholesalers" => JsonResponse(WholesalerSearchJson),
            "/api/v1/commerce/me/wholesalers" => JsonResponse(SalespersonAffiliationsJson),
            "/api/v1/commerce/me/territories" => JsonResponse("""{"items":[]}"""),
            _ => throw new InvalidOperationException($"Unexpected path: {request.RequestUri}")
        });
        WholesalersModel model = AttachContext(new WholesalersModel(CreateApiClient(handler)), nickname: "Ally");

        Assert.IsType<PageResult>(await model.OnPostRequestAsync(new AffiliationRequestForm(AffiliationId, BusinessId, "hi", "Cork", 2), CancellationToken.None));

        Assert.False(model.ApiFailed);
        Assert.Equal("Choose a wholesaler.", model.SummaryErrorMessage);
        Assert.Null(model.FailedBusinessId);
        Assert.Null(model.FailedNote);
    }

    [Fact]
    public async Task Should_PreserveFieldKey_When_WholesalersRequestReturnsUnknownFieldError()
    {
        using var handler = new StubHandler(request => request.RequestUri!.AbsolutePath switch
        {
            var p when p.StartsWith("/api/v1/commerce/affiliations/", StringComparison.Ordinal) => new HttpResponseMessage(HttpStatusCode.BadRequest)
            {
                Content = new StringContent("""{"errors":{"territory":["Territory is invalid."]}}""", Encoding.UTF8, "application/json")
            },
            "/api/v1/commerce/wholesalers" => JsonResponse(WholesalerSearchJson),
            "/api/v1/commerce/me/wholesalers" => JsonResponse(SalespersonAffiliationsJson),
            "/api/v1/commerce/me/territories" => JsonResponse("""{"items":[]}"""),
            _ => throw new InvalidOperationException($"Unexpected path: {request.RequestUri}")
        });
        WholesalersModel model = AttachContext(new WholesalersModel(CreateApiClient(handler)), nickname: "Ally");

        Assert.IsType<PageResult>(await model.OnPostRequestAsync(new AffiliationRequestForm(AffiliationId, BusinessId, "hi", "Cork", 2), CancellationToken.None));

        Assert.False(model.ApiFailed);
        Assert.True(model.ModelState.ContainsKey("territory"));
        Assert.Contains("Territory is invalid.", model.ModelState["territory"]!.Errors.Select(e => e.ErrorMessage));
        Assert.Null(model.SummaryErrorMessage);
        Assert.Null(model.FailedBusinessId);
        Assert.Null(model.FailedNote);
    }

    [Fact]
    public async Task Should_FlashErrorAndRedirectWithSearchState_When_WholesalersEndReturnsConflict()
    {
        using var handler = new StubHandler(_ => new HttpResponseMessage(HttpStatusCode.Conflict));
        WholesalersModel model = AttachContext(new WholesalersModel(CreateApiClient(handler)), nickname: "Ally");

        RedirectToPageResult redirect = Assert.IsType<RedirectToPageResult>(
            await model.OnPostEndAsync(AffiliationId, "Cork", 0, CancellationToken.None));

        Assert.Equal("That affiliation has already changed.", model.TempData["ErrorMessage"]);
        Assert.Equal("Cork", redirect.RouteValues!["query"]);
        Assert.Equal(1, redirect.RouteValues["pageNumber"]);
    }

    // --- Listings/Index ---

    [Fact]
    public async Task Should_ClampQueryParametersAndRedirectEmptyPage_On_ListingsIndex()
    {
        using var handler = new StubHandler(request => request.RequestUri!.AbsolutePath switch
        {
            "/api/v1/members/me" => JsonResponse(OwnMemberJson),
            "/api/v1/listings/nearby" => JsonResponse("""{"place":"Cork","listings":[],"hasMore":false}"""),
            "/api/v1/places" => JsonResponse("""["Cork","Dublin"]"""),
            _ => throw new InvalidOperationException($"Unexpected path: {request.RequestUri}")
        });

        ListingsIndexModel model = AttachContext(new ListingsIndexModel(CreateApiClient(handler)), nickname: "Ally");
        model.Radius = 999;
        model.Kind = (ListingKind)999;
        model.PageNumber = 2;

        RedirectToPageResult redirect = Assert.IsType<RedirectToPageResult>(await model.OnGetAsync(CancellationToken.None));

        Assert.Equal(25, model.Radius);
        Assert.Null(model.Kind);
        Assert.Equal("Cork", model.Place);
        Assert.Equal(1, redirect.RouteValues!["PageNumber"]);
    }

    // --- Requests/Details ---

    [Fact]
    public async Task Should_HydrateExchangeFormFields_When_RequestIsAccepted()
    {
        using var handler = new StubHandler(request => request.RequestUri!.AbsolutePath switch
        {
            var p when p == $"/api/v1/requests/{RequestId}" => JsonResponse(
                $$"""{"id":"{{RequestId}}","listingId":"{{ListingId}}","listingKind":"Item","listingTitle":"Drill","purpose":"Shelf","timing":"Today","status":"Accepted","createdAtUtc":"2026-01-01T00:00:00Z","expiresAtUtc":"2026-01-08T00:00:00Z","isYours":true,"canExtend":false,"memberId":"{{MemberId}}","memberName":"Bri","distanceKm":null}"""),
            "/api/v1/members/me/suspension" => JsonResponse("""{"current":null}"""),
            var p when p == $"/api/v1/exchanges/{RequestId}" => JsonResponse(
                """{"status":"Arranging","agreed":null,"agreedAtUtc":null,"proposed":{"id":"66666666-6666-6666-6666-666666666666","isYours":false,"inReturn":"Jam","returnBy":"2026-06-15"},"closedByYou":null,"closedAtUtc":null,"closeReason":null,"messages":[],"handoverPlan":{"id":"77777777-7777-7777-7777-777777777777","isYours":false,"method":"Meet","day":"2026-06-10","time":"14:30:00","place":"Library","isAccepted":false},"yourReview":{"rating":5,"comment":"Great"}}"""),
            "/api/v1/members/me/area-prompt" => JsonResponse(AreaPromptFalseJson),
            _ => throw new InvalidOperationException($"Unexpected path: {request.RequestUri}")
        });

        CoopMarketApiClient apiClient = CreateApiClient(handler);
        using var cache = new MemoryCache(new MemoryCacheOptions());
        RequestDetailsModel model = AttachContext(
            new RequestDetailsModel(apiClient, new MemberStanding(apiClient, cache, TimeProvider.System), TimeProvider.System),
            nickname: "Ally");

        Assert.IsType<PageResult>(await model.OnGetAsync(RequestId, CancellationToken.None));

        Assert.Equal("Jam", model.InReturn);
        Assert.Equal("2026-06-15", model.ReturnBy);
        Assert.Equal(HandoverMethod.Meet, model.Method);
        Assert.Equal("2026-06-10", model.Day);
        Assert.Equal("14:30", model.Time);
        Assert.Equal("Library", model.Place);
        Assert.Equal(5, model.Rating);
        Assert.Equal("Great", model.Comment);
        Assert.False(model.ApiFailed);
    }

    private static CoopMarketApiClient CreateApiClient(HttpMessageHandler handler) =>
        new(new HttpClient(handler) { BaseAddress = new Uri("https://coopmarket.test") });

    private static ProfileModel CreateProfileModel(HttpMessageHandler handler)
    {
        CoopMarketApiClient apiClient = CreateApiClient(handler);
        return new ProfileModel(
            apiClient,
            new ActiveCommerceSession(apiClient, new RoleSessionCookie(new EphemeralDataProtectionProvider())),
            new ConfigurationBuilder().Build());
    }

    private static RolesModel CreateRolesModel(HttpMessageHandler handler)
    {
        CoopMarketApiClient apiClient = CreateApiClient(handler);
        return new RolesModel(
            apiClient,
            new ActiveCommerceSession(apiClient, new RoleSessionCookie(new EphemeralDataProtectionProvider())));
    }

    private static HttpResponseMessage JsonResponse(string json) =>
        new(HttpStatusCode.OK) { Content = new StringContent(json, Encoding.UTF8, "application/json") };

    private static TModel AttachContext<TModel>(
        TModel model, string? nickname = null, string? sub = null) where TModel : PageModel
    {
        var httpContext = new DefaultHttpContext();
        List<Claim> claims = [];
        if (nickname is not null)
            claims.Add(new Claim("nickname", nickname));
        if (sub is not null)
            claims.Add(new Claim("sub", sub));
        if (claims.Count > 0)
            httpContext.User = new ClaimsPrincipal(new ClaimsIdentity(claims, "Test"));

        var actionContext = new ActionContext(httpContext, new RouteData(), new PageActionDescriptor(), new ModelStateDictionary());
        model.PageContext = new PageContext(actionContext)
        {
            ViewData = new ViewDataDictionary(new EmptyModelMetadataProvider(), actionContext.ModelState)
        };
        model.TempData = new TempDataDictionary(httpContext, new InMemoryTempDataProvider());
        return model;
    }

    private sealed class StubHandler(Func<HttpRequestMessage, HttpResponseMessage> respond) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(respond(request));
    }

    private sealed class InMemoryTempDataProvider : ITempDataProvider
    {
        private Dictionary<string, object?> _data = [];

        public IDictionary<string, object?> LoadTempData(HttpContext context) => _data;

        public void SaveTempData(HttpContext context, IDictionary<string, object?> values) =>
            _data = new Dictionary<string, object?>(values);
    }
}
