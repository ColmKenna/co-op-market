using System.Globalization;
using CoopMarket.Api.Documents;
using CoopMarket.Api.Modules.Ordering.Data;
using CoopMarket.Api.Places;

namespace CoopMarket.Api.Modules.Ordering;

/// <summary>Writes the invoice for an order as a PDF, from what was stored when the order was placed.</summary>
internal static class InvoiceDocument
{
    public const string ContentType = "application/pdf";
    private const float Half = PdfDocument.Width / 2;

    public static string FileName(Order order) => $"invoice-{order.Invoice.Number:D6}-order-{order.Number}.pdf";

    /// <summary>Such as "INV-000012". Each seller has their own numbers.</summary>
    public static string Number(Invoice invoice) => $"INV-{invoice.Number:D6}";

    public static string Date(DateOnly date) => date.ToString("d MMMM yyyy", CultureInfo.InvariantCulture);
    public static string Money(decimal amount) => string.Create(CultureInfo.InvariantCulture, $"{(amount < 0 ? "-" : "")}€{Math.Abs(amount):F2}");
    public static string Percent(decimal rate) => string.Create(CultureInfo.InvariantCulture, $"{rate:0.##}%");

    /// <param name="order">With its lines, VAT and invoice.</param>
    public static byte[] Create(Order order)
    {
        string number = Number(order.Invoice);
        return PdfDocument.Create(
            $"Invoice {number}", order.Seller.Name, $"{order.Seller.Name} · Invoice {number}", order.PlacedAtUtc, pdf =>
            {
                pdf.Text("Invoice", 20, isBold: true);
                pdf.Top += 8;
                WriteFacts(pdf, order);
                pdf.Top += 14;
                WriteParties(pdf, order);
                pdf.Top += 18;
                WriteLines(pdf, order);
                WriteTotals(pdf, order);
                pdf.Top += 18;
                WritePayment(pdf, order);
            });
    }

    /// <summary>How to pay, or who to ask.</summary>
    public static string PaymentInstructions(Order order) =>
        order.Invoice.PaymentInstructions ??
        $"Ask {order.Seller.Name} how they would like to be paid" +
        (Contact(order.Seller) is { Length: > 0 } contact ? $": {contact}." : ".");

    public static string Contact(Party party) =>
        string.Join(" or ", new[] { party.Email, party.Phone }.Where(way => !string.IsNullOrWhiteSpace(way)));

    private static void WriteFacts(PdfDocument pdf, Order order)
    {
        WriteFact(pdf, "Invoice number", Number(order.Invoice));
        WriteFact(pdf, "Invoice date", Date(order.Invoice.IssuedOn));
        WriteFact(pdf, "Due date", Date(order.Invoice.DueOn));
        WriteFact(pdf, "Status", order.Invoice.Status switch
        {
            InvoiceStatus.Unpaid => "Unpaid",
            InvoiceStatus.Void => "Void",
            InvoiceStatus.PartlyPaid => "Partly paid",
            InvoiceStatus.Paid => "Paid",
            InvoiceStatus.Overdue => "Overdue",
            _ => throw new InvalidOperationException($"No word for {order.Invoice.Status}.")
        });
        WriteFact(pdf, "Order", $"{order.Number}, placed on {Date(DateOnly.FromDateTime(Ireland.At(order.PlacedAtUtc).DateTime))}");
        if (order.IsGroupPurchase)
            WriteFact(pdf, "Purchase type", order.GroupName is { Length: > 0 } g ? $"Group Purchase ({g})" : "Group Purchase");
        if (order.Reference is { } reference)
            WriteFact(pdf, "Buyer's reference", reference);
    }

    public static void WriteFact(PdfDocument pdf, string name, string value) =>
        pdf.Row([new PdfCell(name, 0, 120, IsBold: true), new PdfCell(value, 125, PdfDocument.Width - 125)]);

    /// <summary>A line with an amount, under the lines of the invoice.</summary>
    public static void WriteSum(PdfDocument pdf, string name, decimal amount, bool isBold = false) => pdf.Row([
        new PdfCell(name, 90, 323, IsRight: true, IsBold: isBold),
        new PdfCell(Money(amount), 419, PdfDocument.Width - 419, IsRight: true, IsBold: isBold)
    ]);

    public static void WriteParties(PdfDocument pdf, Order order)
    {
        const float width = Half - 12;
        pdf.Row([new PdfCell("Seller", 0, width, IsBold: true), new PdfCell("Buyer", Half, width, IsBold: true)]);
        pdf.Row([new PdfCell(Describe(order.Seller), 0, width), new PdfCell(Describe(order.Buyer), Half, width)]);
        pdf.Top += 10;
        pdf.Row([new PdfCell(order.DeliverTo is null ? "Collection" : "Deliver to", 0, PdfDocument.Width, IsBold: true)]);
        pdf.Row([
            new PdfCell(
                order.DeliverTo is { } to
                    ? Join(", ", to.Name, to.Line1, to.Line2, to.Town, $"Co. {to.County}", to.Postcode)
                    : "The buyer collects the goods from the seller.",
                0, PdfDocument.Width)
        ]);
    }

    private static string Describe(Party party) => Join(
        "\n", party.Name, party.AddressLine1, party.AddressLine2, party.Town, party.Postcode,
        party.VatNumber is { } vat ? $"VAT number {vat}" : null, party.Email, party.Phone);

    private static string Join(string separator, params string?[] parts) =>
        string.Join(separator, parts.Where(part => !string.IsNullOrWhiteSpace(part)));

    private static void WriteLines(PdfDocument pdf, Order order)
    {
        // Keep the head together with the first product.
        pdf.Reserve(70);
        WriteHead();
        foreach (OrderLine line in order.Lines.OrderBy(line => line.Position))
        {
            pdf.Row(
                Cells(
                    line.Name, line.Sku, $"{line.Quantity} × {line.Unit}", Money(line.UnitPrice),
                    line.VatRate is { } rate ? Percent(rate) : "None", Money(line.Total)),
                WriteHead);
            pdf.Top += 5;
        }

        pdf.Line();

        void WriteHead()
        {
            pdf.Row(Cells(
                "Product", null, "Quantity", order.PricesIncludeVat ? "Price with VAT" : "Price without VAT", "VAT rate", "Total",
                isBold: true));
            pdf.Top += 3;
            pdf.Line();
        }

        static PdfCell[] Cells(string name, string? sku, string quantity, string price, string vat, string total, bool isBold = false) =>
        [
            new(name, 0, 180, IsBold: isBold, Note: sku),
            new(quantity, 188, 90, IsBold: isBold),
            new(price, 284, 75, IsRight: true, IsBold: isBold),
            new(vat, 365, 48, IsRight: true, IsBold: isBold),
            new(total, 419, PdfDocument.Width - 419, IsRight: true, IsBold: isBold)
        ];
    }

    private static void WriteTotals(PdfDocument pdf, Order order)
    {
        pdf.Reserve(110 + order.Vats.Count * 13);
        OrderVat[] vats = [.. order.Vats.OrderBy(vat => vat.Rate)];
        decimal delivery = order.PricesIncludeVat ? order.DeliveryFee : order.Net - order.Goods;
        Sum("Goods", order.Goods);
        Sum(order.DeliverTo is null ? "Collection" : "Delivery", delivery);
        if (!order.PricesIncludeVat && vats.Length > 0)
        {
            Sum("Subtotal without VAT", order.Net);
            foreach (OrderVat vat in vats)
                Sum($"VAT at {Percent(vat.Rate)} on {Money(vat.Net)}", vat.Amount);
        }

        bool hasChanged = order.Invoice.Paid > 0 || order.Invoice.Credited > 0;
        Sum(hasChanged ? "Total" : "Total to pay", order.Total, isBold: true);
        if (order.Invoice.Credited > 0)
            Sum("Credited", -order.Invoice.Credited);
        if (order.Invoice.Paid > 0)
            Sum("Paid", -order.Invoice.Paid);
        if (hasChanged)
            Sum("Left to pay", Math.Max(0, order.Invoice.Balance), isBold: true);
        if (vats.Length == 0)
        {
            pdf.Top += 6;
            pdf.Text("No VAT is charged, because the seller isn't registered for it.");
        }
        else if (order.PricesIncludeVat)
        {
            pdf.Top += 6;
            Sum("Total without VAT", order.Net);
            foreach (OrderVat vat in vats)
                Sum($"Included VAT at {Percent(vat.Rate)} on {Money(vat.Net)}", vat.Amount);
        }

        void Sum(string name, decimal amount, bool isBold = false) => WriteSum(pdf, name, amount, isBold);
    }

    private static void WritePayment(PdfDocument pdf, Order order)
    {
        pdf.Reserve(50);
        if (order.Invoice.Status == InvoiceStatus.Void)
        {
            pdf.Text("This invoice is void", 11, isBold: true);
            pdf.Top += 2;
            pdf.Text("The seller took it back, so there is nothing to pay.");
            return;
        }

        if (!order.Invoice.IsOpen)
        {
            pdf.Text("This invoice is paid", 11, isBold: true);
            return;
        }

        pdf.Text("How to pay", 11, isBold: true);
        pdf.Top += 2;
        pdf.Text($"Pay {Money(order.Invoice.Balance)} to the seller by {Date(order.Invoice.DueOn)}, and mention {Number(order.Invoice)}.");
        pdf.Top += 4;
        pdf.Text(PaymentInstructions(order));
    }
}
