using System.Text;
using CoopMarket.Api.Email;
using CoopMarket.Api.Modules.Members;
using CoopMarket.Api.Modules.Ordering.Data;
using CoopMarket.Api.Places;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace CoopMarket.Api.Modules.Ordering;

/// <summary>Emails invoices, payment confirmations, credit notes and confirmations of a withdrawal to buyers. An invoice also confirms the order.</summary>
internal sealed class DocumentMailer(
    OrderingDbContext db, IMemberDirectory members, IAccountDetails accounts, IApiEmailSender sender,
    IOptions<ApiEmailOptions> options, TimeProvider clock, ILogger<DocumentMailer> logger)
{
    private const int BatchSize = 50;

    /// <summary>Spread over about a day. After that the document is only on the website.</summary>
    public const int MaxAttempts = 10;

    private static readonly TimeSpan LongestWait = TimeSpan.FromHours(6);

    public async Task SendWaitingAsync(CancellationToken token)
    {
        if (!sender.IsConfigured)
            return;
        DateTimeOffset now = clock.GetUtcNow();
        DocumentEmail[] waiting = await db.DocumentEmails.AsNoTracking().Where(email => email.DueAtUtc <= now)
            .OrderBy(email => email.DueAtUtc).ThenBy(email => email.Id).Take(BatchSize).ToArrayAsync(token);
        if (waiting.Length == 0)
            return;

        var orders = await LoadOrdersAsync(waiting, token);
        Guid[] buyers = [.. orders.Values.Select(order => order.BuyerId).Distinct()];
        Dictionary<Guid, string> accountIds = await members.FindAccountIdsAsync(buyers, token);
        EmailRecipients recipients = await EmailRecipients.LoadAsync(accounts, accountIds.Values, token);
        await using IApiEmailSession session = sender.OpenSession();
        foreach (DocumentEmail item in waiting)
        {
            int attempt = item.Attempts + 1;
            // Counted from this moment, because the emails before this one may have taken minutes.
            DateTimeOffset next = clock.GetUtcNow() + WaitAfter(attempt);
            IQueryable<DocumentEmail> email = db.DocumentEmails.Where(waits => waits.Id == item.Id);
            // Another copy of the API may be doing the same. Whoever changes the time first sends it.
            if (await email.Where(waits => waits.DueAtUtc == item.DueAtUtc).ExecuteUpdateAsync(
                    update => update.SetProperty(waits => waits.DueAtUtc, next).SetProperty(waits => waits.Attempts, attempt),
                    token) == 0)
                continue;

            try
            {
                Order order = orders[(item.Kind, item.OrderId)];
                if (accountIds.TryGetValue(order.BuyerId, out string? accountId))
                    await SendAsync(item, order, recipients.EmailFor(accountId), session, token);
            }
            catch (Exception error) when (!token.IsCancellationRequested)
            {
                bool isLast = attempt >= MaxAttempts;
                logger.Log(
                    isLast ? LogLevel.Error : LogLevel.Warning, error,
                    "The {Kind} of order {OrderId} was not emailed (attempt {Attempt}). It will be tried again: {IsTriedAgain}",
                    item.Kind, item.OrderId, attempt, !isLast);
                if (!isLast)
                    continue;
            }

            // Even when the API is stopping: an email that was sent and stays in the queue would be sent again.
            await email.ExecuteDeleteAsync(CancellationToken.None);
        }
    }

    internal static TimeSpan WaitAfter(int attempt)
    {
        var wait = TimeSpan.FromMinutes(5 * Math.Pow(2, attempt - 1));
        return wait < LongestWait ? wait : LongestWait;
    }

    private async Task<Dictionary<(DocumentKind, Guid), Order>> LoadOrdersAsync(DocumentEmail[] waiting, CancellationToken token)
    {
        Dictionary<(DocumentKind, Guid), Order> orders = [];
        foreach (var group in waiting.GroupBy(item => item.Kind))
        {
            Guid[] ids = [.. group.Select(item => item.OrderId).Distinct()];
            var query = db.Orders.AsNoTracking().AsSplitQuery().Where(order => ids.Contains(order.Id));
            IQueryable<Order> documents = group.Key switch
            {
                DocumentKind.Invoice => query.Include(o => o.Invoice).Include(o => o.Lines).Include(o => o.Vats),
                DocumentKind.Receipt => query.Include(o => o.Invoice).Include(o => o.Payments),
                DocumentKind.CreditNote => query.Include(o => o.Invoice).Include(o => o.CreditNotes).ThenInclude(n => n.Vats),
                DocumentKind.Withdrawal => query.Include(o => o.Withdrawals).Include(o => o.Lines).Include(o => o.Steps),
                _ => query
            };
            foreach (Order order in await documents.ToArrayAsync(token))
                orders.Add((group.Key, order.Id), order);
        }

        return orders;
    }

    private async Task SendAsync(DocumentEmail item, Order order, string? email, IApiEmailSession session, CancellationToken token)
    {
        if (string.IsNullOrWhiteSpace(email))
            return;
        if (Write(order, item, options.Value.WebsiteUrl) is not { } written)
            return;
        await session.SendAsync(
            new ApiEmailMessage(
                email, written.Subject, written.Body,
                written.Pdf is null ? null : new ApiEmailAttachment(written.FileName, InvoiceDocument.ContentType, written.Pdf)),
            token);
    }

    /// <returns>Null when there is nothing to confirm any more.</returns>
    private static (string Subject, string Body, string FileName, byte[]? Pdf)? Write(Order order, DocumentEmail item, string websiteUrl)
    {
        switch (item.Kind)
        {
            case DocumentKind.Invoice:
                return (
                    order.IsGroupPurchase
                        ? $"Your Group Purchase order {order.Number} and invoice from {order.Seller.Name}"
                        : $"Your order {order.Number} and invoice from {order.Seller.Name}",
                    Body(order, websiteUrl),
                    InvoiceDocument.FileName(order), InvoiceDocument.Create(order));
            case DocumentKind.Receipt:
                if (order.Invoice.Status != InvoiceStatus.Paid)
                    return null;
                return (
                    $"{order.Seller.Name} received your payment for order {order.Number}", ReceiptBody(order, websiteUrl),
                    ReceiptDocument.FileName(order), ReceiptDocument.Create(order));
            case DocumentKind.CreditNote:
                CreditNote note = order.CreditNotes.Single(note => note.Id == item.CreditNoteId);
                return (
                    $"Credit note from {order.Seller.Name} for order {order.Number}", CreditNoteBody(order, note, websiteUrl),
                    CreditNoteDocument.FileName(note), CreditNoteDocument.Create(order, note));
            case DocumentKind.Withdrawal:
                Withdrawal withdrawal = order.Withdrawals.Single(withdrawal => withdrawal.Id == item.WithdrawalId);
                return (
                    $"You withdrew from your purchase from {order.Seller.Name}, order {order.Number}",
                    Close(
                        new StringBuilder(WithdrawalWords.Confirm(order, withdrawal)).AppendLine().AppendLine("Your order:"), order,
                        websiteUrl), "", null);
            default:
                throw new InvalidOperationException($"No document for {item.Kind}.");
        }
    }

    internal static string ReceiptBody(Order order, string websiteUrl) => Close(
        new StringBuilder()
            .AppendLine($"{InvoiceDocument.Number(order.Invoice)} for order {order.Number} from {order.Seller.Name} is paid in full.")
            .AppendLine().AppendLine("A confirmation is attached. You can also see the payments with your order:"),
        order, websiteUrl);

    internal static string CreditNoteBody(Order order, CreditNote note, string websiteUrl)
    {
        string amount = InvoiceDocument.Money(note.Total), left = InvoiceDocument.Money(Math.Abs(order.Invoice.Balance));
        StringBuilder body = new StringBuilder()
            .AppendLine($"{order.Seller.Name} gave you a credit note of {amount} for {InvoiceDocument.Number(order.Invoice)}, order {order.Number}.")
            .AppendLine().AppendLine("Their reason:").AppendLine(note.Reason).AppendLine();
        body.AppendLine(order.Invoice.Balance switch
        {
            > 0 => $"You still have to pay {left}.",
            < 0 => $"You paid {left} more than you had to. Agree with the seller how you get it back.",
            _ => "You have nothing left to pay."
        });
        return Close(
            body.AppendLine().AppendLine("The credit note is attached. You can also find it with your order:"), order, websiteUrl);
    }

    internal static string Body(Order order, string websiteUrl)
    {
        string placedOn = InvoiceDocument.Date(DateOnly.FromDateTime(Ireland.At(order.PlacedAtUtc).DateTime));
        var body = new StringBuilder();
        body.AppendLine($"You placed order {order.Number} with {order.Seller.Name} on {placedOn}.").AppendLine();
        if (order.IsGroupPurchase)
            body.AppendLine(order.GroupName is { Length: > 0 } g ? $"Group Purchase: {g}" : "Group Purchase").AppendLine();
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
        if (WithdrawalWords.AboutTheRight(order, websiteUrl) is { Length: > 0 } right)
            body.AppendLine().Append(right);
        return Close(
            body.AppendLine().AppendLine("The invoice is attached. You can also find it with your order:"), order, websiteUrl);
    }

    /// <summary>Ends an email with the link to the order and whom to ask.</summary>
    private static string Close(StringBuilder body, Order order, string websiteUrl)
    {
        body.AppendLine($"{websiteUrl.TrimEnd('/')}/orders/{order.Id}");
        if (InvoiceDocument.Contact(order.Seller) is { Length: > 0 } contact)
            body.AppendLine().AppendLine($"Questions about the order? Contact {order.Seller.Name}: {contact}.");
        return body.ToString();
    }
}
