using CoopMarket.Api.Documents;
using CoopMarket.Api.Modules.Ordering.Data;

namespace CoopMarket.Api.Modules.Ordering;

/// <summary>Writes a credit note as a PDF.</summary>
internal static class CreditNoteDocument
{
    /// <summary>Such as "CN-000003". Each seller has their own numbers.</summary>
    public static string Number(CreditNote note) => $"CN-{note.Number:D6}";

    public static string FileName(CreditNote note) => $"credit-note-{note.Number:D6}.pdf";

    /// <param name="order">With its invoice.</param>
    /// <param name="note">With its VAT.</param>
    public static byte[] Create(Order order, CreditNote note) => PdfDocument.Create(
        $"Credit note {Number(note)}", order.Seller.Name, $"{order.Seller.Name} · Credit note {Number(note)}", order.PlacedAtUtc, pdf =>
        {
            pdf.Text("Credit note", 20, isBold: true);
            pdf.Top += 8;
            InvoiceDocument.WriteFact(pdf, "Credit note number", Number(note));
            InvoiceDocument.WriteFact(pdf, "Date", InvoiceDocument.Date(note.IssuedOn));
            InvoiceDocument.WriteFact(
                pdf, "For invoice", $"{InvoiceDocument.Number(order.Invoice)} of {InvoiceDocument.Date(order.Invoice.IssuedOn)}");
            InvoiceDocument.WriteFact(pdf, "Order", $"{order.Number}");
            pdf.Top += 14;
            InvoiceDocument.WriteParties(pdf, order);
            pdf.Top += 14;
            pdf.Text("Reason", isBold: true);
            pdf.Text(note.Reason);
            pdf.Top += 14;
            pdf.Line();
            foreach (CreditNoteVat vat in note.Vats.OrderBy(vat => vat.Rate))
            {
                InvoiceDocument.WriteSum(pdf, $"Goods and delivery at {InvoiceDocument.Percent(vat.Rate)} VAT", vat.Net);
                InvoiceDocument.WriteSum(pdf, $"VAT at {InvoiceDocument.Percent(vat.Rate)}", vat.Amount);
            }

            InvoiceDocument.WriteSum(pdf, "Total credited", note.Total, isBold: true);
        });
}

/// <summary>Confirms to the buyer that their invoice is paid, as a PDF.</summary>
internal static class ReceiptDocument
{
    public static string FileName(Order order) => $"payment-invoice-{order.Invoice.Number:D6}.pdf";

    /// <param name="order">With its invoice and payments.</param>
    public static byte[] Create(Order order)
    {
        string number = InvoiceDocument.Number(order.Invoice);
        return PdfDocument.Create(
            $"Payment confirmation {number}", order.Seller.Name, $"{order.Seller.Name} · Payment confirmation for {number}",
            order.PlacedAtUtc, pdf =>
            {
                pdf.Text("Payment confirmation", 20, isBold: true);
                pdf.Top += 8;
                InvoiceDocument.WriteFact(pdf, "Invoice", $"{number} of {InvoiceDocument.Date(order.Invoice.IssuedOn)}");
                InvoiceDocument.WriteFact(pdf, "Order", $"{order.Number}");
                pdf.Top += 14;
                InvoiceDocument.WriteParties(pdf, order);
                pdf.Top += 14;
                pdf.Line();
                InvoiceDocument.WriteSum(pdf, "Invoice total", order.Total);
                if (order.Invoice.Credited > 0)
                    InvoiceDocument.WriteSum(pdf, "Credited", order.Invoice.Credited);
                foreach (Payment payment in order.Payments.Where(payment => payment.UndoneAtUtc is null)
                             .OrderBy(payment => payment.PaidOn).ThenBy(payment => payment.RecordedAtUtc))
                    InvoiceDocument.WriteSum(
                        pdf,
                        $"Received on {InvoiceDocument.Date(payment.PaidOn)}" + (payment.Reference is { } text ? $", {text}" : ""),
                        payment.Amount);
                InvoiceDocument.WriteSum(pdf, "Left to pay", Math.Max(0, order.Invoice.Balance), isBold: true);
            });
    }
}
