using CoopMarket.Api.Modules.Alerts;
using CoopMarket.Api.Modules.Alerts.Data;
using CoopMarket.Api.Modules.Exchanges.Data;
using CoopMarket.Api.Places;
using Microsoft.EntityFrameworkCore;

namespace CoopMarket.Api.Modules.Exchanges;

/// <param name="PassedOnAtUtc">When the sharer's part went to their account at Stripe, or null while we still hold it.</param>
internal sealed record PaymentResponse(
    int GrossCents, int? PlatformShareCents, int? NetCents, DateTimeOffset? PaidAtUtc, bool CheckoutOpen, DateTimeOffset? PassedOnAtUtc)
{
    public static PaymentResponse? From(SharingPayment? payment) => payment is null ? null :
        new(payment.GrossCents, payment.PlatformShareCents, payment.NetCents, payment.PaidAtUtc,
            payment is { SessionId: not null, PaidAtUtc: null }, payment.TransferredAtUtc);
}

internal sealed record CheckoutResponse(string? Url);

internal sealed class SharingPayments(
    ExchangesDbContext db, ExchangeWriter writer, ISharingCheckout checkout, AlertSender<ExchangesDbContext> alerts, TimeProvider clock)
{
    public async Task<IResult> StartAsync(Exchange exchange, Guid termsId, CancellationToken token)
    {
        if (exchange.Status != ExchangeStatus.Agreed || exchange.AgreedId != termsId || exchange.Payment is not { } payment)
            return Results.Conflict();
        if (payment.PaidAtUtc is not null)
            return Results.Ok(new CheckoutResponse(null));

        DateOnly today = Ireland.Today(clock);
        if (!await db.Messages.AnyAsync(m => m.Id == termsId && (m.ReturnBy == null || m.ReturnBy >= today), token))
            return Results.Conflict();

        if (payment.SessionId is not null)
        {
            CheckoutSession? existing = await CheckAsync(exchange, expire: false, token);
            return existing is null ? Unavailable() : Results.Ok(new CheckoutResponse(existing.Url));
        }

        // Retries for the same version share a session. Never release its URL before the row is saved.
        string key = $"sharing-{termsId:N}-{Convert.ToHexString(exchange.Version)}";
        if (await checkout.CreateAsync(exchange.Id, payment.GrossCents, key, token) is not { Status: "open" } session)
            return Unavailable();

        bool saved = await writer.ChangeAsync(exchange.Id, current =>
        {
            if (current.Status != ExchangeStatus.Agreed || current.AgreedId != termsId ||
                current.Payment is not { PaidAtUtc: null } pending)
                return false;
            if (pending.SessionId is not null)
                return pending.SessionId == session.Id;

            pending.SessionId = session.Id;
            pending.NextCheckAtUtc = clock.GetUtcNow().AddMinutes(1);
            return true;
        }, token);
        return saved ? Results.Ok(new CheckoutResponse(session.Url)) : Results.Conflict();
    }

    public async Task<IResult> RefreshAsync(Exchange exchange, bool expire, CancellationToken token)
    {
        if (exchange.Payment is not { SessionId: not null, PaidAtUtc: null })
            return Results.NoContent();

        CheckoutSession? session = await CheckAsync(exchange, expire, token);
        // Stripe doesn't expire a session that was paid in the meantime. Find out whether that is why.
        if (session is null && expire)
            session = await CheckAsync(exchange, expire: false, token);
        return session is null || (expire && session.Status == "open") ? Unavailable() : Results.NoContent();
    }

    private async Task<CheckoutSession?> CheckAsync(Exchange exchange, bool expire, CancellationToken token)
    {
        SharingPayment payment = exchange.Payment!;
        CheckoutSession? session = await checkout.ReadAsync(exchange.Id, payment.GrossCents, payment.SessionId!, expire, token);
        if (session is null || session.Status == "open")
            return session;

        bool canBePaid = (await FindPayableAsync([exchange], token)).Contains(exchange.Request.SharerId);
        await writer.ChangeAsync(exchange.Id, current => Apply(current, session, canBePaid), token);
        return session;
    }

    /// <summary>The sharers who set up payouts, so that they needn't do anything to get their money.</summary>
    private async Task<HashSet<Guid>> FindPayableAsync(IEnumerable<Exchange> exchanges, CancellationToken token)
    {
        Guid[] sharerIds = [.. exchanges.Select(exchange => exchange.Request.SharerId).Distinct()];
        return await db.PayoutAccounts
            .Where(account => sharerIds.Contains(account.MemberId) &&
                              (account.Status == PayoutStatus.Ready || account.Status == PayoutStatus.Checking))
            .Select(account => account.MemberId).ToHashSetAsync(token);
    }

    private bool Apply(Exchange current, CheckoutSession session, bool canBePaid)
    {
        if (current.Payment is not { PaidAtUtc: null } payment || payment.SessionId != session.Id)
            return false;

        if (session.Status == "paid")
        {
            payment.Complete(clock.GetUtcNow());
            // What was paid after they cancelled goes back to the seeker.
            writer.AlertOther(
                current, current.Request.SeekerId,
                canBePaid || current.Status == ExchangeStatus.Cancelled ? AlertKind.SharingPaymentReceived : AlertKind.PayoutSetupNeeded);
            return true;
        }

        if (session.Status != "expired")
            return false;
        payment.SessionId = null;
        payment.NextCheckAtUtc = null;
        return true;
    }

    // A member can close the browser without returning from checkout. Check those sessions too.
    public async Task CheckDueAsync(CancellationToken token)
    {
        if (!checkout.IsConfigured)
            return;

        DateTimeOffset now = clock.GetUtcNow();
        List<Exchange> due = await db.Exchanges.Include(e => e.Request)
            .Where(e => e.Payment!.NextCheckAtUtc <= now)
            .OrderBy(e => e.Payment!.NextCheckAtUtc).ThenBy(e => e.Id).Take(25).ToListAsync(token);
        if (due.Count == 0)
            return;

        HashSet<Guid> payable = await FindPayableAsync(due, token);
        foreach (Exchange exchange in due)
        {
            SharingPayment payment = exchange.Payment!;
            CheckoutSession? session = await checkout.ReadAsync(exchange.Id, payment.GrossCents, payment.SessionId!, false, token);
            if (session is { Status: "open" } && !exchange.IsBeforeHandover)
                session = await checkout.ReadAsync(exchange.Id, payment.GrossCents, payment.SessionId!, true, token);
            if (session is null || !Apply(exchange, session, payable.Contains(exchange.Request.SharerId)))
                payment.NextCheckAtUtc = clock.GetUtcNow().AddMinutes(1);
        }

        try
        {
            await db.SaveChangesAsync(token);
        }
        catch (DbUpdateConcurrencyException)
        {
            // A return from checkout or a change to the exchange won. Retry the unsaved batch next tick.
            return;
        }
        await alerts.DeliverAsync(token);
    }

    private static IResult Unavailable() => Results.StatusCode(StatusCodes.Status503ServiceUnavailable);
}
