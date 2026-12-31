using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using CoopMarket.Web.Pages.Orders;
using CoopMarket.Web.Services;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.ModelBinding;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.AspNetCore.Mvc.ViewFeatures;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.Time.Testing;

namespace CoopMarket.Api.UnitTests;

public sealed class OrdersPageModelCharacterizationTests
{
    private static readonly Guid OrderId = Guid.Parse("11111111-1111-1111-1111-111111111111");
    private static readonly Guid NoteId = Guid.Parse("22222222-2222-2222-2222-222222222222");
    private static readonly Guid ExistingPaymentId = Guid.Parse("33333333-3333-3333-3333-333333333333");
    private static readonly Guid ExistingNoteId = Guid.Parse("44444444-4444-4444-4444-444444444444");
    private static readonly Guid ExistingMessageId = Guid.Parse("55555555-5555-5555-5555-555555555555");
    private static readonly Guid ExistingRatingId = Guid.Parse("66666666-6666-6666-6666-666666666666");
    private static readonly Guid ExistingWithdrawalId = Guid.Parse("77777777-7777-7777-7777-777777777777");
    private static readonly DateTimeOffset FixedUtcNow = new(2026, 7, 20, 12, 0, 0, TimeSpan.Zero);
    private static readonly JsonSerializerOptions WebJson = new(JsonSerializerDefaults.Web);

    // --- Orders/Details GET ---

    [Fact]
    public async Task Should_PrefillDispatchedFieldsAndInitializeTokens_When_DetailsLoadsDispatchedOrder()
    {
        OrderDto order = CreateOrder(
            status: OrderStatus.Dispatched,
            expectedOn: new DateOnly(2026, 7, 25),
            courier: "An Post",
            tracking: "IE12345",
            balance: 42.50m);
        using var handler = new StubHandler(request => request.RequestUri!.AbsolutePath == $"/api/v1/orders/{OrderId}"
            ? JsonResponse(order)
            : throw new InvalidOperationException($"Unexpected path: {request.RequestUri}"));

        DetailsModel model = AttachContext(CreateDetailsModel(handler));

        Assert.IsType<PageResult>(await model.OnGetAsync(OrderId, CancellationToken.None));
        Assert.NotNull(model.Order);
        Assert.Equal("2026-07-25", model.ExpectedOn);
        Assert.Equal("An Post", model.Courier);
        Assert.Equal("IE12345", model.Tracking);
        Assert.NotEqual(Guid.Empty, model.PaymentId);
        Assert.Equal(42.50m, model.Amount);
        Assert.Equal("2026-07-20", model.PaidOn);
        Assert.NotEqual(Guid.Empty, model.NoteId);
        Assert.NotEqual(Guid.Empty, model.MessageId);
        Assert.NotEqual(Guid.Empty, model.RatingId);
    }

    [Fact]
    public async Task Should_PreserveExistingTokens_When_DetailsReloadsWithNonEmptyGuids()
    {
        OrderDto order = CreateOrder(balance: 99m);
        using var handler = new StubHandler(_ => JsonResponse(order));

        DetailsModel model = AttachContext(CreateDetailsModel(handler));
        model.PaymentId = ExistingPaymentId;
        model.Amount = 15m;
        model.PaidOn = "2026-07-18";
        model.NoteId = ExistingNoteId;
        model.MessageId = ExistingMessageId;
        model.RatingId = ExistingRatingId;

        Assert.IsType<PageResult>(await model.OnGetAsync(OrderId, CancellationToken.None));
        Assert.Equal(ExistingPaymentId, model.PaymentId);
        Assert.Equal(15m, model.Amount);
        Assert.Equal("2026-07-18", model.PaidOn);
        Assert.Equal(ExistingNoteId, model.NoteId);
        Assert.Equal(ExistingMessageId, model.MessageId);
        Assert.Equal(ExistingRatingId, model.RatingId);
    }

    [Fact]
    public async Task Should_ReturnForbidOrNotFound_When_DetailsGetReceives403Or404()
    {
        using var forbiddenHandler = new StubHandler(_ => new HttpResponseMessage(HttpStatusCode.Forbidden));
        DetailsModel forbiddenModel = AttachContext(CreateDetailsModel(forbiddenHandler));
        Assert.IsType<ForbidResult>(await forbiddenModel.OnGetAsync(OrderId, CancellationToken.None));

        using var notFoundHandler = new StubHandler(_ => new HttpResponseMessage(HttpStatusCode.NotFound));
        DetailsModel notFoundModel = AttachContext(CreateDetailsModel(notFoundHandler));
        Assert.IsType<NotFoundResult>(await notFoundModel.OnGetAsync(OrderId, CancellationToken.None));
    }

    [Fact]
    public async Task Should_StreamPdfWithNoStoreHeader_When_DetailsDownloadsInvoiceOrCreditNote()
    {
        using var handler = new StubHandler(request => request.RequestUri!.AbsolutePath switch
        {
            var p when p == $"/api/v1/orders/{OrderId}/invoice" => PdfResponse("%PDF-1.4", "\"INV-1001.pdf\""),
            var p when p == $"/api/v1/orders/{OrderId}/credit-notes/{NoteId}" => PdfResponse("%PDF-1.4", fileName: null),
            _ => throw new InvalidOperationException($"Unexpected path: {request.RequestUri}")
        });

        DetailsModel invoiceModel = AttachContext(CreateDetailsModel(handler));
        FileStreamResult invoiceFile = Assert.IsType<FileStreamResult>(
            await invoiceModel.OnGetInvoiceAsync(OrderId, CancellationToken.None));
        Assert.Equal("no-store", invoiceModel.Response.Headers.CacheControl.ToString());
        Assert.Equal("application/pdf", invoiceFile.ContentType);
        Assert.Equal("INV-1001.pdf", invoiceFile.FileDownloadName);

        DetailsModel creditModel = AttachContext(CreateDetailsModel(handler));
        FileStreamResult creditFile = Assert.IsType<FileStreamResult>(
            await creditModel.OnGetCreditNoteAsync(OrderId, NoteId, CancellationToken.None));
        Assert.Equal("no-store", creditModel.Response.Headers.CacheControl.ToString());
        Assert.Equal("application/pdf", creditFile.ContentType);
        Assert.Equal("credit-note.pdf", creditFile.FileDownloadName);
    }

    [Fact]
    public async Task Should_FallbackToOnGetAsync_When_PdfDownloadHasNoContent()
    {
        OrderDto order = CreateOrder();
        using var handler = new StubHandler(request => request.RequestUri!.AbsolutePath switch
        {
            var p when p == $"/api/v1/orders/{OrderId}/invoice" => new HttpResponseMessage(HttpStatusCode.ServiceUnavailable),
            var p when p == $"/api/v1/orders/{OrderId}" => JsonResponse(order),
            _ => throw new InvalidOperationException($"Unexpected path: {request.RequestUri}")
        });

        DetailsModel model = AttachContext(CreateDetailsModel(handler));

        Assert.IsType<PageResult>(await model.OnGetInvoiceAsync(OrderId, CancellationToken.None));
        Assert.NotNull(model.Order);
        Assert.Equal(string.Empty, model.Response.Headers.CacheControl.ToString());
    }

    // --- Orders/Details POST ---

    [Fact]
    public async Task Should_SetWasRefusedAndSkipDispatchedPrefill_When_DetailsPostHasInvalidModelState()
    {
        OrderDto order = CreateOrder(
            status: OrderStatus.Dispatched,
            expectedOn: new DateOnly(2026, 7, 25),
            courier: "An Post",
            tracking: "IE12345");
        using var handler = new StubHandler(request => request.RequestUri!.AbsolutePath == $"/api/v1/orders/{OrderId}"
            ? JsonResponse(order)
            : throw new InvalidOperationException($"Unexpected path: {request.RequestUri}"));

        DetailsModel model = AttachContext(CreateDetailsModel(handler));
        model.ExpectedOn = "not-a-date";
        model.Courier = "Typed Courier";
        model.Tracking = "TYPED-1";
        model.ModelState.AddModelError(nameof(DetailsModel.Amount), "Not a number.");

        Assert.IsType<PageResult>(await model.OnPostSendAsync(OrderId, CancellationToken.None));
        Assert.True(model.WasRefused);
        Assert.Equal("not-a-date", model.ExpectedOn);
        Assert.Equal("Typed Courier", model.Courier);
        Assert.Equal("TYPED-1", model.Tracking);
    }

    [Fact]
    public async Task Should_RedirectWithStatusMessage_When_DetailsPostHandlersSucceed()
    {
        using var handler = new StubHandler(_ => new HttpResponseMessage(HttpStatusCode.NoContent));
        (Func<DetailsModel, Task<IActionResult>> Invoke, string ExpectedMessage)[] cases =
        [
            (m => m.OnPostPrepareAsync(OrderId, CancellationToken.None),
                "The buyer knows that you are preparing the order."),
            (m =>
                {
                    m.ConfirmSending = true;
                    return m.OnPostSendAsync(OrderId, CancellationToken.None);
                },
                "Saved. The buyer can see it on their order."),
            (m => m.OnPostDeliverAsync(OrderId, CancellationToken.None),
                "Saved. The buyer has 14 days to say that something is wrong. After that, the order completes by itself."),
            (m => m.OnPostCancelAsync(OrderId, CancellationToken.None),
                "The order is cancelled, its invoice is void, and the products are for sale again."),
            (m => m.OnPostPayAsync(OrderId, CancellationToken.None),
                "The payment is recorded, and the buyer knows."),
            (m => m.OnPostUndoAsync(OrderId, CancellationToken.None),
                "The payment is undone, and the buyer sees your reason."),
            (m => m.OnPostCreditAsync(OrderId, CancellationToken.None),
                "The buyer gets the credit note by email."),
            (m => m.OnPostReceivedAsync(OrderId, CancellationToken.None),
                "Thank you. The order is complete."),
            (m => m.OnPostWriteAsync(OrderId, CancellationToken.None),
                "Your message is sent."),
            (m => m.OnPostSettledAsync(OrderId, CancellationToken.None),
                "The dispute is closed, and the order is complete."),
            (m =>
                {
                    m.ConfirmRating = true;
                    return m.OnPostRateAsync(OrderId, CancellationToken.None);
                },
                "Thank you. Your rating is published without your name.")
        ];

        foreach ((Func<DetailsModel, Task<IActionResult>> invoke, string expectedMessage) in cases)
        {
            DetailsModel model = AttachContext(CreateDetailsModel(handler));
            RedirectToPageResult redirect = Assert.IsType<RedirectToPageResult>(await invoke(model));
            Assert.Null(redirect.PageName);
            Assert.Equal(OrderId, redirect.RouteValues!["id"]);
            Assert.Equal(expectedMessage, model.TempData["StatusMessage"]);
        }
    }

    [Fact]
    public async Task Should_ReturnForbidOrNotFound_When_DetailsPostReceives403Or404()
    {
        using var forbiddenHandler = new StubHandler(_ => new HttpResponseMessage(HttpStatusCode.Forbidden));
        DetailsModel forbiddenModel = AttachContext(CreateDetailsModel(forbiddenHandler));
        Assert.IsType<ForbidResult>(await forbiddenModel.OnPostPrepareAsync(OrderId, CancellationToken.None));

        using var notFoundHandler = new StubHandler(_ => new HttpResponseMessage(HttpStatusCode.NotFound));
        DetailsModel notFoundModel = AttachContext(CreateDetailsModel(notFoundHandler));
        Assert.IsType<NotFoundResult>(await notFoundModel.OnPostPrepareAsync(OrderId, CancellationToken.None));
    }

    [Fact]
    public async Task Should_ClearModelStateResetTokensAndAddConflictMessage_When_DetailsPostReceives409()
    {
        OrderDto order = CreateOrder(balance: 20m);
        using var handler = new StubHandler(request => request.RequestUri!.AbsolutePath switch
        {
            var p when p == $"/api/v1/orders/{OrderId}/status" => new HttpResponseMessage(HttpStatusCode.Conflict),
            var p when p == $"/api/v1/orders/{OrderId}" => JsonResponse(order),
            _ => throw new InvalidOperationException($"Unexpected path: {request.RequestUri}")
        });

        DetailsModel model = AttachContext(CreateDetailsModel(handler));
        model.PaymentId = ExistingPaymentId;
        model.NoteId = ExistingNoteId;
        model.MessageId = ExistingMessageId;
        model.RatingId = ExistingRatingId;
        model.ModelState.SetModelValue(nameof(DetailsModel.Reason), "stale", "stale");
        model.ModelState.MarkFieldValid(nameof(DetailsModel.Reason));

        Assert.IsType<PageResult>(await model.OnPostCancelAsync(OrderId, CancellationToken.None));
        Assert.True(model.WasRefused);
        Assert.False(model.ModelState.ContainsKey(nameof(DetailsModel.Reason)));
        Assert.NotEqual(Guid.Empty, model.PaymentId);
        Assert.NotEqual(ExistingPaymentId, model.PaymentId);
        Assert.NotEqual(Guid.Empty, model.NoteId);
        Assert.NotEqual(ExistingNoteId, model.NoteId);
        Assert.NotEqual(Guid.Empty, model.MessageId);
        Assert.NotEqual(ExistingMessageId, model.MessageId);
        Assert.NotEqual(Guid.Empty, model.RatingId);
        Assert.NotEqual(ExistingRatingId, model.RatingId);
        Assert.Contains(
            "The order changed in the meantime. Here is how it stands now.",
            model.ModelState[string.Empty]!.Errors.Select(e => e.ErrorMessage));
    }

    [Fact]
    public async Task Should_PopulateFlatModelStateErrors_When_DetailsPostReceives400()
    {
        OrderDto order = CreateOrder();
        using var handler = new StubHandler(request => request.RequestUri!.AbsolutePath switch
        {
            var p when p == $"/api/v1/orders/{OrderId}/credit-notes/{ExistingNoteId}" => new HttpResponseMessage(HttpStatusCode.BadRequest)
            {
                Content = new StringContent(
                    """{"errors":{"CreditAmount":["Amount must be positive."],"CreditReason":["Give a reason."]}}""",
                    Encoding.UTF8, "application/json")
            },
            var p when p == $"/api/v1/orders/{OrderId}" => JsonResponse(order),
            _ => throw new InvalidOperationException($"Unexpected path: {request.RequestUri}")
        });

        DetailsModel model = AttachContext(CreateDetailsModel(handler));
        model.NoteId = ExistingNoteId;

        Assert.IsType<PageResult>(await model.OnPostCreditAsync(OrderId, CancellationToken.None));
        Assert.True(model.WasRefused);
        Assert.Contains("Amount must be positive.", model.ModelState[nameof(DetailsModel.CreditAmount)]!.Errors.Select(e => e.ErrorMessage));
        Assert.Contains("Give a reason.", model.ModelState[nameof(DetailsModel.CreditReason)]!.Errors.Select(e => e.ErrorMessage));
        Assert.False(model.ModelState.ContainsKey(string.Empty));
    }

    [Fact]
    public async Task Should_AddGenericFallbackError_When_DetailsPostReceives500()
    {
        OrderDto order = CreateOrder();
        using var handler = new StubHandler(request => request.RequestUri!.AbsolutePath switch
        {
            var p when p == $"/api/v1/orders/{OrderId}/receipt" => new HttpResponseMessage(HttpStatusCode.InternalServerError),
            var p when p == $"/api/v1/orders/{OrderId}" => JsonResponse(order),
            _ => throw new InvalidOperationException($"Unexpected path: {request.RequestUri}")
        });

        DetailsModel model = AttachContext(CreateDetailsModel(handler));

        Assert.IsType<PageResult>(await model.OnPostReceivedAsync(OrderId, CancellationToken.None));
        Assert.True(model.WasRefused);
        Assert.Contains(
            "Unable to save that. Please try again.",
            model.ModelState[string.Empty]!.Errors.Select(e => e.ErrorMessage));
    }

    // --- Orders/Withdraw ---

    [Fact]
    public async Task Should_LoadOrderAndInitializeWithdrawalId_When_WithdrawGetSucceedsForOwner()
    {
        OrderDto order = CreateOrder(isYours: true);
        using var handler = new StubHandler(_ => JsonResponse(order));

        WithdrawModel model = AttachContext(new WithdrawModel(CreateApiClient(handler)));

        Assert.IsType<PageResult>(await model.OnGetAsync(OrderId, CancellationToken.None));
        Assert.NotNull(model.Order);
        Assert.NotEqual(Guid.Empty, model.WithdrawalId);
    }

    [Fact]
    public async Task Should_ReturnForbidOrNotFound_When_WithdrawGetIsUnauthorizedMissingOrNotYours()
    {
        using var forbiddenHandler = new StubHandler(_ => new HttpResponseMessage(HttpStatusCode.Forbidden));
        WithdrawModel forbiddenModel = AttachContext(new WithdrawModel(CreateApiClient(forbiddenHandler)));
        Assert.IsType<ForbidResult>(await forbiddenModel.OnGetAsync(OrderId, CancellationToken.None));

        using var notFoundHandler = new StubHandler(_ => new HttpResponseMessage(HttpStatusCode.NotFound));
        WithdrawModel notFoundModel = AttachContext(new WithdrawModel(CreateApiClient(notFoundHandler)));
        Assert.IsType<NotFoundResult>(await notFoundModel.OnGetAsync(OrderId, CancellationToken.None));

        using var notYoursHandler = new StubHandler(_ => JsonResponse(CreateOrder(isYours: false)));
        WithdrawModel notYoursModel = AttachContext(new WithdrawModel(CreateApiClient(notYoursHandler)));
        Assert.IsType<NotFoundResult>(await notYoursModel.OnGetAsync(OrderId, CancellationToken.None));
    }

    [Fact]
    public async Task Should_RedirectToOrderDetailsWithMessage_When_WithdrawPostSucceeds()
    {
        using var handler = new StubHandler(_ => new HttpResponseMessage(HttpStatusCode.NoContent));
        WithdrawModel model = AttachContext(new WithdrawModel(CreateApiClient(handler)));
        model.WithdrawalId = ExistingWithdrawalId;
        model.Positions = [1, 2];

        RedirectToPageResult redirect = Assert.IsType<RedirectToPageResult>(
            await model.OnPostAsync(OrderId, CancellationToken.None));

        Assert.Equal("/Orders/Details", redirect.PageName);
        Assert.Equal(OrderId, redirect.RouteValues!["id"]);
        Assert.Equal(
            "You withdrew from what you chose. We are emailing you a confirmation, and the seller knows.",
            model.TempData["StatusMessage"]);
    }

    [Fact]
    public async Task Should_ReturnForbidOrNotFound_When_WithdrawPostReceives403Or404()
    {
        using var forbiddenHandler = new StubHandler(_ => new HttpResponseMessage(HttpStatusCode.Forbidden));
        WithdrawModel forbiddenModel = AttachContext(new WithdrawModel(CreateApiClient(forbiddenHandler)));
        Assert.IsType<ForbidResult>(await forbiddenModel.OnPostAsync(OrderId, CancellationToken.None));

        using var notFoundHandler = new StubHandler(_ => new HttpResponseMessage(HttpStatusCode.NotFound));
        WithdrawModel notFoundModel = AttachContext(new WithdrawModel(CreateApiClient(notFoundHandler)));
        Assert.IsType<NotFoundResult>(await notFoundModel.OnPostAsync(OrderId, CancellationToken.None));
    }

    [Fact]
    public async Task Should_ResetWithdrawalStateAndAddConflictMessage_When_WithdrawPostReceives409()
    {
        OrderDto order = CreateOrder(isYours: true);
        using var handler = new StubHandler(request => request.RequestUri!.AbsolutePath switch
        {
            var p when p == $"/api/v1/orders/{OrderId}/withdrawals/{ExistingWithdrawalId}" => new HttpResponseMessage(HttpStatusCode.Conflict),
            var p when p == $"/api/v1/orders/{OrderId}" => JsonResponse(order),
            _ => throw new InvalidOperationException($"Unexpected path: {request.RequestUri}")
        });

        WithdrawModel model = AttachContext(new WithdrawModel(CreateApiClient(handler)));
        model.WithdrawalId = ExistingWithdrawalId;
        model.Positions = [1, 3];
        model.ModelState.SetModelValue(nameof(WithdrawModel.Positions), "1,3", "1,3");

        Assert.IsType<PageResult>(await model.OnPostAsync(OrderId, CancellationToken.None));
        Assert.False(model.ModelState.ContainsKey(nameof(WithdrawModel.Positions)));
        Assert.NotEqual(Guid.Empty, model.WithdrawalId);
        Assert.NotEqual(ExistingWithdrawalId, model.WithdrawalId);
        Assert.Empty(model.Positions);
        Assert.Contains(
            "The order changed in the meantime. Here is how it stands now.",
            model.ModelState[string.Empty]!.Errors.Select(e => e.ErrorMessage));
    }

    [Fact]
    public async Task Should_PopulateValidationOrFallbackError_When_WithdrawPostReceives400Or500()
    {
        OrderDto order = CreateOrder(isYours: true);
        using var badRequestHandler = new StubHandler(request => request.RequestUri!.AbsolutePath switch
        {
            var p when p == $"/api/v1/orders/{OrderId}/withdrawals/{ExistingWithdrawalId}" => new HttpResponseMessage(HttpStatusCode.BadRequest)
            {
                Content = new StringContent("""{"errors":{"Positions":["Choose at least one line."]}}""", Encoding.UTF8, "application/json")
            },
            var p when p == $"/api/v1/orders/{OrderId}" => JsonResponse(order),
            _ => throw new InvalidOperationException($"Unexpected path: {request.RequestUri}")
        });
        WithdrawModel badRequestModel = AttachContext(new WithdrawModel(CreateApiClient(badRequestHandler)));
        badRequestModel.WithdrawalId = ExistingWithdrawalId;

        Assert.IsType<PageResult>(await badRequestModel.OnPostAsync(OrderId, CancellationToken.None));
        Assert.Contains(
            "Choose at least one line.",
            badRequestModel.ModelState[nameof(WithdrawModel.Positions)]!.Errors.Select(e => e.ErrorMessage));

        using var serverErrorHandler = new StubHandler(request => request.RequestUri!.AbsolutePath switch
        {
            var p when p == $"/api/v1/orders/{OrderId}/withdrawals/{ExistingWithdrawalId}" => new HttpResponseMessage(HttpStatusCode.InternalServerError),
            var p when p == $"/api/v1/orders/{OrderId}" => JsonResponse(order),
            _ => throw new InvalidOperationException($"Unexpected path: {request.RequestUri}")
        });
        WithdrawModel serverErrorModel = AttachContext(new WithdrawModel(CreateApiClient(serverErrorHandler)));
        serverErrorModel.WithdrawalId = ExistingWithdrawalId;

        Assert.IsType<PageResult>(await serverErrorModel.OnPostAsync(OrderId, CancellationToken.None));
        Assert.Contains(
            "Unable to save that. Please try again. It counts only once.",
            serverErrorModel.ModelState[string.Empty]!.Errors.Select(e => e.ErrorMessage));
    }

    // --- Orders/Again ---

    [Fact]
    public async Task Should_ReturnForbidOrNotFound_When_AgainGetIsUnauthorizedMissingOrNotYours()
    {
        using var forbiddenHandler = new StubHandler(_ => new HttpResponseMessage(HttpStatusCode.Forbidden));
        AgainModel forbiddenModel = AttachContext(new AgainModel(CreateApiClient(forbiddenHandler)));
        Assert.IsType<ForbidResult>(await forbiddenModel.OnGetAsync(OrderId, CancellationToken.None));

        using var notFoundHandler = new StubHandler(_ => new HttpResponseMessage(HttpStatusCode.NotFound));
        AgainModel notFoundModel = AttachContext(new AgainModel(CreateApiClient(notFoundHandler)));
        Assert.IsType<NotFoundResult>(await notFoundModel.OnGetAsync(OrderId, CancellationToken.None));

        using var notYoursHandler = new StubHandler(_ => JsonResponse(CreateOrder(isYours: false)));
        AgainModel notYoursModel = AttachContext(new AgainModel(CreateApiClient(notYoursHandler)));
        Assert.IsType<NotFoundResult>(await notYoursModel.OnGetAsync(OrderId, CancellationToken.None));
    }

    [Fact]
    public async Task Should_TellCartAndRedirect_When_AgainPostSucceeds()
    {
        var copy = new CartCopyDto(2, ["Honey"], [new ChangedCopyDto("Apples", 5, 3)]);
        using var handler = new StubHandler(request => request.RequestUri!.AbsolutePath == $"/api/v1/cart/orders/{OrderId}"
            ? JsonResponse(copy)
            : throw new InvalidOperationException($"Unexpected path: {request.RequestUri}"));

        AgainModel model = AttachContext(new AgainModel(CreateApiClient(handler)));

        RedirectToPageResult redirect = Assert.IsType<RedirectToPageResult>(
            await model.OnPostAsync(OrderId, CancellationToken.None));

        Assert.Equal("/Cart", redirect.PageName);
        Assert.Equal("The products are in your cart, at today's prices.", model.TempData["CartStatus"]);
        Assert.Equal(
            "You can't buy now: Honey.\nQuantities changed to what you can buy: Apples (3 instead of 5).",
            model.TempData["CartChanges"]);
    }

    [Fact]
    public async Task Should_HandleForbiddenNotFoundAndServerError_When_AgainPostFails()
    {
        using var forbiddenHandler = new StubHandler(_ => new HttpResponseMessage(HttpStatusCode.Forbidden));
        AgainModel forbiddenModel = AttachContext(new AgainModel(CreateApiClient(forbiddenHandler)));
        Assert.IsType<ForbidResult>(await forbiddenModel.OnPostAsync(OrderId, CancellationToken.None));

        using var notFoundHandler = new StubHandler(_ => new HttpResponseMessage(HttpStatusCode.NotFound));
        AgainModel notFoundModel = AttachContext(new AgainModel(CreateApiClient(notFoundHandler)));
        Assert.IsType<NotFoundResult>(await notFoundModel.OnPostAsync(OrderId, CancellationToken.None));

        OrderDto order = CreateOrder(isYours: true);
        using var serverErrorHandler = new StubHandler(request => request.RequestUri!.AbsolutePath switch
        {
            var p when p == $"/api/v1/cart/orders/{OrderId}" => new HttpResponseMessage(HttpStatusCode.InternalServerError),
            var p when p == $"/api/v1/orders/{OrderId}" => JsonResponse(order),
            _ => throw new InvalidOperationException($"Unexpected path: {request.RequestUri}")
        });
        AgainModel errorModel = AttachContext(new AgainModel(CreateApiClient(serverErrorHandler)));

        Assert.IsType<PageResult>(await errorModel.OnPostAsync(OrderId, CancellationToken.None));
        Assert.True(errorModel.HasFailed);
        Assert.NotNull(errorModel.Order);
    }

    private static CoopMarketApiClient CreateApiClient(HttpMessageHandler handler) =>
        new(new HttpClient(handler) { BaseAddress = new Uri("https://coopmarket.test") });

    private static DetailsModel CreateDetailsModel(HttpMessageHandler handler) =>
        new(CreateApiClient(handler), new FakeTimeProvider(FixedUtcNow));

    private static OrderDto CreateOrder(
        bool isYours = true,
        OrderStatus status = OrderStatus.Placed,
        DateOnly? expectedOn = null,
        string? courier = null,
        string? tracking = null,
        decimal balance = 10m) =>
        new(
            OrderId,
            Number: 1001,
            IsYours: isYours,
            Status: status,
            PlacedAtUtc: FixedUtcNow,
            BuyerId: null,
            Seller: new PartyDto("Farm", "1 Main", null, "Cork", null, null, "farm@coopmarket.test", null),
            Buyer: new PartyDto("Shop", "2 High", null, "Cork", null, null, "shop@coopmarket.test", null),
            DeliverTo: null,
            Reference: null,
            WishedOn: null,
            Term: PaymentTerm.Net14,
            PricesIncludeVat: false,
            Goods: 10m,
            DeliveryFee: 0m,
            Net: 10m,
            Vat: 0m,
            Total: 10m,
            Lines: [],
            Vats: [],
            Invoice: new InvoiceDto(1001, new DateOnly(2026, 7, 20), new DateOnly(2026, 8, 3), InvoiceStatus.Unpaid, Balance: balance),
            Steps: [],
            ExpectedOn: expectedOn,
            Courier: courier,
            Tracking: tracking);

    private static HttpResponseMessage JsonResponse<T>(T payload) =>
        new(HttpStatusCode.OK)
        {
            Content = new StringContent(JsonSerializer.Serialize(payload, WebJson), Encoding.UTF8, "application/json")
        };

    private static HttpResponseMessage PdfResponse(string body, string? fileName)
    {
        var response = new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new ByteArrayContent(Encoding.UTF8.GetBytes(body))
        };
        response.Content.Headers.ContentType = new MediaTypeHeaderValue("application/pdf");
        if (fileName is not null)
            response.Content.Headers.ContentDisposition = new ContentDispositionHeaderValue("attachment") { FileName = fileName };
        return response;
    }

    private static TModel AttachContext<TModel>(TModel model) where TModel : PageModel
    {
        var httpContext = new DefaultHttpContext();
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
