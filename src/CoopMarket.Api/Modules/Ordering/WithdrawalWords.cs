using System.Text;
using CoopMarket.Api.Modules.Commerce.Data;
using CoopMarket.Api.Modules.Ordering.Data;
using CoopMarket.Api.Places;

namespace CoopMarket.Api.Modules.Ordering;

/// <summary>What the law has private customers told about changing their mind, in a form that they can keep.</summary>
internal static class WithdrawalWords
{
    /// <summary>For the email that confirms the order. Empty for a business.</summary>
    public static string AboutTheRight(Order order, string websiteUrl)
    {
        if (order.BuyerRole != CommerceRole.Customer)
            return "";
        string[] final = [.. order.Lines.Where(line => line.IsFinalSale).OrderBy(line => line.Position).Select(line => line.Name)];
        var text = new StringBuilder();
        text.AppendLine("Changing your mind");
        if (final.Length > 0)
            text.AppendLine($"The seller said before you ordered that you can't change your mind about: {string.Join(", ", final)}.");
        if (final.Length == order.Lines.Count)
            return text.ToString();

        text.AppendLine(
                $"You can withdraw from {(final.Length > 0 ? "the rest of this purchase" : "this purchase")} without giving a reason, until {Order.DaysAfterDelivery} days after you receive it. " +
                "Use \"Withdraw from contract here\" on the page of your order, or tell the seller in a clear statement, such as an email or a letter.")
            .AppendLine($"{websiteUrl.TrimEnd('/')}/orders/{order.Id}")
            .AppendLine(Consequences)
            .AppendLine()
            .AppendLine("You can use this form, but you don't have to:")
            .AppendLine($"To {Address(order.Seller)}:")
            .AppendLine("I give notice that I withdraw from my contract of sale of these goods: ...")
            .AppendLine($"Order {order.Number}, received on: ...")
            .AppendLine("My name and address: ...")
            .AppendLine("Date, and signature if this is on paper: ...");
        return text.ToString();
    }

    /// <summary>Confirms the statement, with its content and time, as the law asks.</summary>
    /// <param name="order">With its lines and withdrawals.</param>
    public static string Confirm(Order order, Withdrawal withdrawal)
    {
        DateOnly settleBy = Ireland.Day(withdrawal.AtUtc).AddDays(Withdrawal.DaysToSettle);
        bool isSent = order.Steps.Any(step => step.Status == OrderStatus.Dispatched && step.AtUtc <= withdrawal.AtUtc);
        var text = new StringBuilder();
        text.AppendLine(
                $"We received your statement on {InvoiceDocument.Date(Ireland.Day(withdrawal.AtUtc))} at {Ireland.At(withdrawal.AtUtc):HH:mm}, and told {order.Seller.Name}.")
            .AppendLine()
            .AppendLine($"{order.Buyer.Name} withdraws from the purchase of these goods in order {order.Number}:");
        foreach (OrderLine line in order.Lines.Where(line => line.WithdrawalId == withdrawal.Id).OrderBy(line => line.Position))
            text.AppendLine($"- {line.Name}, {line.Quantity} × {line.Unit}: {InvoiceDocument.Money(line.Total)}");
        text.AppendLine().AppendLine(isSent
            ? $"Send the goods back by {InvoiceDocument.Date(settleBy)} to {Address(order.Seller)}. You pay for sending them, unless the seller agrees otherwise. " +
              $"What you paid for them comes back by {InvoiceDocument.Date(settleBy)}, but the seller may wait until the goods are back or you show that you sent them."
            : $"The seller hasn't sent them, so there is nothing to send back. What you paid for them comes back by {InvoiceDocument.Date(settleBy)}.");
        text.AppendLine("You get a credit note for them in another email.");
        return text.ToString();
    }

    private const string Consequences =
        "Send the goods back within 14 days after you withdraw, and pay for sending them yourself. The seller pays back the price within 14 days, " +
        "and also standard delivery if you keep nothing, but may wait until the goods are back or you show that you sent them. " +
        "You may have to pay for lost value if you did more with the goods than you needed to look at them.";

    private static string Address(Party seller) => string.Join(
        ", ",
        new[] { seller.Name, seller.AddressLine1, seller.AddressLine2, seller.Town, seller.Postcode, seller.Email }
            .Where(part => !string.IsNullOrWhiteSpace(part)));
}
