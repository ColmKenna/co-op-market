using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
using System.Text.Json.Serialization;
using CoopMarket.Api.Email;
using CoopMarket.Api.Modules.Exchanges.Data;
using Microsoft.Extensions.Options;
using Polly;

namespace CoopMarket.Api.Modules.Exchanges;

/// <summary>Passes a sharer's part of one payment on to them.</summary>
/// <param name="ExchangeId">What was paid for.</param>
/// <param name="Cents">Their part.</param>
/// <param name="SessionId">The checkout session that it was paid in.</param>
/// <param name="AccountId">Their account at Stripe.</param>
internal sealed record PayoutTransfer(Guid ExchangeId, int Cents, string SessionId, string AccountId);

internal enum TransferOutcome
{
    /// <summary>Stripe didn't answer clearly, so the money may have moved.</summary>
    Unknown,
    Sent,

    /// <summary>No money moved.</summary>
    NotSent
}

/// <param name="Outcome">What happened.</param>
/// <param name="Id">The transfer, when it was sent.</param>
internal sealed record TransferResult(TransferOutcome Outcome, string? Id = null);

/// <summary>The accounts that members get their money in. Each answer is null when Stripe can't be reached or refuses.</summary>
internal interface IPayoutProvider
{
    bool IsConfigured { get; }

    /// <summary>Opens an account for a member. Safe to repeat.</summary>
    /// <returns>Its ID.</returns>
    Task<string?> CreateAccountAsync(Guid memberId, string email, CancellationToken cancellationToken);

    /// <summary>Makes an address that works once, where the member can fill in or change their details.</summary>
    Task<string?> CreateLinkAsync(string accountId, bool isReady, CancellationToken cancellationToken);

    Task<PayoutStatus?> ReadStatusAsync(string accountId, CancellationToken cancellationToken);

    /// <summary>The last payment into the member's bank account. Also null when there was none.</summary>
    Task<BankPayout?> FindLatestPayoutAsync(string accountId, CancellationToken cancellationToken);

    /// <summary>Looks for a transfer that was sent although nobody heard back.</summary>
    Task<TransferResult> FindTransferAsync(PayoutTransfer transfer, CancellationToken cancellationToken);

    /// <param name="transfer">What to send.</param>
    /// <param name="key">The same for every repeat of one try, and different for the next.</param>
    /// <param name="cancellationToken">Stops the call.</param>
    Task<TransferResult> SendTransferAsync(PayoutTransfer transfer, string key, CancellationToken cancellationToken);

    /// <returns>Whether it is closed. It can't be while there is money in it.</returns>
    Task<bool> CloseAccountAsync(string accountId, CancellationToken cancellationToken);
}

/// <summary>
///     Uses Stripe Connect. The seeker pays us, and we transfer the sharer's part to their account, from which Stripe pays
///     their bank. Until that account is ready, the money stays with Stripe in our own balance.
/// </summary>
internal sealed class StripePayouts(
    HttpClient http, IConfiguration configuration, IOptions<ApiEmailOptions> site, ILogger<StripePayouts> logger) : IPayoutProvider
{
    private const string ApiVersion = "2026-12-16.endive";
    private const string Accounts = "v2/core/accounts";

    private readonly string? _secret = StripeKey.Find(configuration);
    public bool IsConfigured => _secret is not null;

    public async Task<string?> CreateAccountAsync(Guid memberId, string email, CancellationToken cancellationToken)
    {
        using HttpRequestMessage request = Post(Accounts, JsonContent.Create(new
        {
            contact_email = email,
            dashboard = "express",
            identity = new { country = "IE", entity_type = "individual" },
            configuration = new
            {
                recipient = new { capabilities = new { stripe_balance = new { stripe_transfers = new { requested = true } } } }
            },
            defaults = new { responsibilities = new { fees_collector = "application", losses_collector = "application" } }
        }), $"payout-account-{memberId:N}");
        return (await SendAsync<Account>(request, cancellationToken)).Body?.Id is { Length: > 0 and <= 255 } id ? id : null;
    }

    public async Task<string?> CreateLinkAsync(string accountId, bool isReady, CancellationToken cancellationToken)
    {
        string page = $"{site.Value.WebsiteUrl.TrimEnd('/')}/account/payouts";
        string refresh = $"{page}?handler=Refresh";
        // Stripe has a page to change everything for members who are done, and a form with what is missing for the others.
        object useCase = isReady
            ? new { type = "account_dashboard", account_dashboard = new { refresh_url = refresh } }
            : new
            {
                type = "account_onboarding",
                account_onboarding = new
                {
                    collection_options = new { fields = "eventually_due" },
                    refresh_url = refresh,
                    return_url = $"{page}?handler=Return"
                }
            };
        using HttpRequestMessage request = Post(
            "v2/core/account_links", JsonContent.Create(new { account = accountId, use_case = useCase }), Guid.NewGuid().ToString());
        string? url = (await SendAsync<Link>(request, cancellationToken)).Body?.Url;
        return Uri.TryCreate(url, UriKind.Absolute, out Uri? uri) &&
               uri is { Scheme: "https", IsDefaultPort: true, UserInfo: "" } && uri.Host.EndsWith(".stripe.com", StringComparison.Ordinal)
            ? url
            : null;
    }

    public async Task<PayoutStatus?> ReadStatusAsync(string accountId, CancellationToken cancellationToken)
    {
        using HttpRequestMessage request = Get(
            $"{Accounts}/{Uri.EscapeDataString(accountId)}?include%5B0%5D=configuration.recipient");
        return (await SendAsync<Account>(request, cancellationToken)).Body is { } account && account.Id == accountId
            ? Describe(account.Configuration?.Recipient?.Capabilities?.StripeBalance)
            : null;
    }

    private static PayoutStatus Describe(Balance? balance)
    {
        if (balance?.StripeTransfers is not { } transfers)
            return PayoutStatus.Unfinished;

        Capability[] needed = balance.Payouts is { } payouts ? [transfers, payouts] : [transfers];
        string?[] solutions = [.. needed.SelectMany(capability => capability.StatusDetails ?? []).Select(detail => detail.Resolution)];
        if (needed.All(capability => capability.Status == "active"))
            return PayoutStatus.Ready;
        if (needed.Any(capability => capability.Status is "rejected" or "unsupported") || solutions.Contains("contact_stripe"))
            return PayoutStatus.Refused;
        if (solutions.Contains("provide_info"))
            return PayoutStatus.Unfinished;
        return solutions.Contains("no_resolution") || needed.Any(capability => capability.Status == "pending")
            ? PayoutStatus.Checking
            : PayoutStatus.Unfinished;
    }

    public async Task<BankPayout?> FindLatestPayoutAsync(string accountId, CancellationToken cancellationToken)
    {
        using HttpRequestMessage request = Get("v1/payouts?limit=1");
        request.Headers.Add("Stripe-Account", accountId);
        return (await SendAsync<Page<Payout>>(request, cancellationToken)).Body?.Data is [{ Id: { Length: > 0 and <= 255 } id } payout, ..]
            ? new BankPayout(id, payout.Status == "failed")
            : null;
    }

    public async Task<TransferResult> FindTransferAsync(PayoutTransfer transfer, CancellationToken cancellationToken)
    {
        using HttpRequestMessage request = Get($"v1/transfers?limit=1&transfer_group={GroupOf(transfer)}");
        return (await SendAsync<Page<Transfer>>(request, cancellationToken)).Body?.Data switch
        {
            null => new(TransferOutcome.Unknown),
            [] => new(TransferOutcome.NotSent),
            [var found, ..] => Check(found, transfer)
        };
    }

    public async Task<TransferResult> SendTransferAsync(PayoutTransfer transfer, string key, CancellationToken cancellationToken)
    {
        using HttpRequestMessage read = Get(
            $"v1/checkout/sessions/{Uri.EscapeDataString(transfer.SessionId)}?expand%5B%5D=payment_intent");
        // Without the charge, Stripe would take the money from what others paid, or refuse until this payment settles.
        if ((await SendAsync<Session>(read, cancellationToken)).Body is not { PaymentStatus: "paid", PaymentIntent.LatestCharge: { Length: > 0 } charge })
            return new(TransferOutcome.Unknown);

        using HttpRequestMessage request = Post("v1/transfers", new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["amount"] = transfer.Cents.ToString(CultureInfo.InvariantCulture),
            ["currency"] = "eur",
            ["destination"] = transfer.AccountId,
            ["source_transaction"] = charge,
            ["transfer_group"] = GroupOf(transfer)
        }), key);
        Reply<Transfer> reply = await SendAsync<Transfer>(request, cancellationToken);
        return reply.Body is { } sent ? Check(sent, transfer) : new(reply.WasRefused ? TransferOutcome.NotSent : TransferOutcome.Unknown);
    }

    public async Task<bool> CloseAccountAsync(string accountId, CancellationToken cancellationToken)
    {
        using HttpRequestMessage request = Post(
            $"{Accounts}/{Uri.EscapeDataString(accountId)}/close",
            JsonContent.Create(new { applied_configurations = new[] { "recipient" } }), Guid.NewGuid().ToString());
        Reply<Account> reply = await SendAsync<Account>(request, cancellationToken);
        return reply.Body is { Closed: true } || reply.Status == HttpStatusCode.NotFound;
    }

    private static string GroupOf(PayoutTransfer transfer) => $"sharing-{transfer.ExchangeId:N}";

    private TransferResult Check(Transfer found, PayoutTransfer expected)
    {
        if (found is { Id: { Length: > 0 and <= 255 } id, Currency: "eur", Livemode: false } &&
            found.Amount == expected.Cents && found.Destination == expected.AccountId)
            return new(TransferOutcome.Sent, id);

        logger.LogError("The transfer for {ExchangeId} at Stripe isn't the one we asked for", expected.ExchangeId);
        return new(TransferOutcome.Unknown);
    }

    private static HttpRequestMessage Get(string path) => new(HttpMethod.Get, "https://api.stripe.com/" + path);

    private static HttpRequestMessage Post(string path, HttpContent content, string key)
    {
        var request = new HttpRequestMessage(HttpMethod.Post, "https://api.stripe.com/" + path) { Content = content };
        request.Headers.Add("Idempotency-Key", key);
        return request;
    }

    private async Task<Reply<T>> SendAsync<T>(HttpRequestMessage request, CancellationToken cancellationToken) where T : class
    {
        if (!IsConfigured)
            return new(null, null);

        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", _secret);
        request.Headers.Add("Stripe-Version", ApiVersion);
        try
        {
            using HttpResponseMessage response = await http.SendAsync(request, cancellationToken);
            if (response.IsSuccessStatusCode)
                return new(response.StatusCode, await response.Content.ReadFromJsonAsync<T>(cancellationToken));

            logger.LogWarning(
                "Stripe answered {Status} ({Code}) to {Method} {Path}", (int)response.StatusCode,
                await ReadErrorCodeAsync(response, cancellationToken), request.Method, request.RequestUri!.AbsolutePath);
            return new(response.StatusCode, null);
        }
        catch (Exception error) when (error is HttpRequestException or JsonException or ExecutionRejectedException or OperationCanceledException)
        {
            cancellationToken.ThrowIfCancellationRequested();
            logger.LogWarning(
                "Stripe can't be used for {Method} {Path} ({ErrorType})", request.Method, request.RequestUri!.AbsolutePath, error.GetType().Name);
            return new(null, null);
        }
    }

    /// <summary>Only the code, because the message can hold what a member typed.</summary>
    private static async Task<string?> ReadErrorCodeAsync(HttpResponseMessage response, CancellationToken cancellationToken)
    {
        try
        {
            return (await response.Content.ReadFromJsonAsync<Failure>(cancellationToken))?.Error?.Code;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    /// <param name="Status">Null when there was no answer.</param>
    /// <param name="Body">Null unless Stripe did what we asked.</param>
    private sealed record Reply<T>(HttpStatusCode? Status, T? Body) where T : class
    {
        /// <summary>Whether Stripe did nothing. After a conflict, a time-out or an error of its own, it may have.</summary>
        public bool WasRefused =>
            Status is >= HttpStatusCode.BadRequest and < HttpStatusCode.InternalServerError
                and not (HttpStatusCode.RequestTimeout or HttpStatusCode.Conflict or HttpStatusCode.TooManyRequests);
    }

    private sealed record Failure(FailureDetail? Error);

    private sealed record FailureDetail(string? Code);

    private sealed record Page<T>(T[]? Data);

    private sealed record Link(string? Url);

    private sealed record Payout(string? Id, string? Status);

    private sealed record Transfer(string? Id, int? Amount, string? Currency, string? Destination, bool? Livemode);

    private sealed record Session(
        [property: JsonPropertyName("payment_status")] string? PaymentStatus,
        [property: JsonPropertyName("payment_intent")] Intent? PaymentIntent);

    private sealed record Intent([property: JsonPropertyName("latest_charge")] string? LatestCharge);

    private sealed record Account(string? Id, bool? Closed, AccountConfiguration? Configuration);

    private sealed record AccountConfiguration(Recipient? Recipient);

    private sealed record Recipient(Capabilities? Capabilities);

    private sealed record Capabilities([property: JsonPropertyName("stripe_balance")] Balance? StripeBalance);

    private sealed record Balance([property: JsonPropertyName("stripe_transfers")] Capability? StripeTransfers, Capability? Payouts);

    private sealed record Capability(
        string? Status, [property: JsonPropertyName("status_details")] StatusDetail[]? StatusDetails);

    private sealed record StatusDetail(string? Resolution);
}
