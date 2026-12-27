using System.Text;
using CoopMarket.Api.Email;
using CoopMarket.Api.Modules.Members;
using CoopMarket.Api.Modules.Ordering.Data;
using CoopMarket.Api.Places;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace CoopMarket.Api.Modules.Ordering;

/// <summary>Emails each new invoice to the buyer. That email also confirms the order.</summary>
internal sealed class InvoiceMailer(
    OrderingDbContext db, IMemberDirectory members, IAccountDetails accounts, IApiEmailSender sender,
    IOptions<ApiEmailOptions> options, TimeProvider clock, ILogger<InvoiceMailer> logger)
{
    private const int BatchSize = 50;

    /// <summary>Spread over about a day. After that the invoice is only on the website.</summary>
    public const int MaxAttempts = 10;

    private static readonly TimeSpan LongestWait = TimeSpan.FromHours(6);

    public async Task SendWaitingAsync(CancellationToken token)
    {
        if (!sender.IsConfigured)
            return;
        DateTimeOffset now = clock.GetUtcNow();
        var waiting = await db.Invoices.Where(invoice => invoice.EmailDueAtUtc <= now)
            .OrderBy(invoice => invoice.EmailDueAtUtc).ThenBy(invoice => invoice.OrderId).Take(BatchSize)
            .Select(invoice => new { invoice.OrderId, invoice.EmailDueAtUtc, invoice.EmailAttempts }).ToArrayAsync(token);
        foreach (var item in waiting)
        {
            int attempt = item.EmailAttempts + 1;
            DateTimeOffset? next = attempt < MaxAttempts ? now + WaitAfter(attempt) : null;
            IQueryable<Invoice> invoice = db.Invoices.Where(waits => waits.OrderId == item.OrderId);
            // Another copy of the API may be doing the same. Whoever changes the time first sends it.
            if (await invoice.Where(waits => waits.EmailDueAtUtc == item.EmailDueAtUtc).ExecuteUpdateAsync(
                    update => update.SetProperty(waits => waits.EmailDueAtUtc, next).SetProperty(waits => waits.EmailAttempts, attempt),
                    token) == 0)
                continue;

            try
            {
                await SendAsync(item.OrderId, token);
                await invoice.ExecuteUpdateAsync(
                    update => update.SetProperty(waits => waits.EmailDueAtUtc, (DateTimeOffset?)null), token);
            }
            catch (Exception error) when (!token.IsCancellationRequested)
            {
                logger.Log(
                    next is null ? LogLevel.Error : LogLevel.Warning, error,
                    "The invoice of order {OrderId} was not emailed (attempt {Attempt}). The next attempt is at {NextAtUtc}",
                    item.OrderId, attempt, next);
            }
        }
    }

    internal static TimeSpan WaitAfter(int attempt)
    {
        var wait = TimeSpan.FromMinutes(5 * Math.Pow(2, attempt - 1));
        return wait < LongestWait ? wait : LongestWait;
    }

    private async Task SendAsync(Guid orderId, CancellationToken token)
    {
        Order order = await db.Orders.WithInvoice().SingleAsync(sold => sold.Id == orderId, token);
        // Nobody to write to when the buyer left in the meantime.
        if (!(await members.FindAccountIdsAsync([order.BuyerId], token)).TryGetValue(order.BuyerId, out string? accountId))
            return;
        string? email = (await accounts.GetAsync(accountId, token)).Email;
        if (string.IsNullOrWhiteSpace(email))
            return;
        await sender.SendAsync(
            new ApiEmailMessage(
                email, $"Your order {order.Number} and invoice from {order.Seller.Name}", Body(order, options.Value.WebsiteUrl),
                new ApiEmailAttachment(InvoiceDocument.FileName(order), InvoiceDocument.ContentType, InvoiceDocument.Create(order))),
            token);
    }

    internal static string Body(Order order, string websiteUrl)
    {
        string placedOn = InvoiceDocument.Date(DateOnly.FromDateTime(Ireland.At(order.PlacedAtUtc).DateTime));
        var body = new StringBuilder();
        body.AppendLine($"You placed order {order.Number} with {order.Seller.Name} on {placedOn}.").AppendLine();
        foreach (OrderLine line in order.Lines.OrderBy(line => line.Position))
            body.AppendLine($"- {line.Name}, {line.Quantity} × {line.Unit}: {InvoiceDocument.Money(line.Total)}");
        body.AppendLine().AppendLine(order.DeliverTo is { } to
            ? $"It goes to {to.Name}, {to.Line1}, {to.Town}, Co. {to.County}."
            : "You collect it from the seller.");
        body.AppendLine().AppendLine(
            $"Total to pay: {InvoiceDocument.Money(order.Total)}" +
            (order.Vat > 0 ? $", with {InvoiceDocument.Money(order.Vat)} VAT." : "."));
        body.AppendLine(
            $"Pay the seller by {InvoiceDocument.Date(order.Invoice.DueOn)}, and mention {InvoiceDocument.Number(order.Invoice)}. " +
            "coop-market doesn't take payments.");
        body.AppendLine().AppendLine("How to pay:").AppendLine(InvoiceDocument.PaymentInstructions(order));
        body.AppendLine().AppendLine("The invoice is attached. You can also find it with your order:")
            .AppendLine($"{websiteUrl.TrimEnd('/')}/orders/{order.Id}");
        if (InvoiceDocument.Contact(order.Seller) is { Length: > 0 } contact)
            body.AppendLine().AppendLine($"Questions about the order? Contact {order.Seller.Name}: {contact}.");
        return body.ToString();
    }
}
