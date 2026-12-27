using System.Text;
using System.Text.RegularExpressions;
using CoopMarket.Api.Documents;
using CoopMarket.Api.Modules.Commerce.Data;
using CoopMarket.Api.Modules.Ordering;
using CoopMarket.Api.Modules.Ordering.Data;

namespace CoopMarket.Api.UnitTests;

public sealed class InvoiceDocumentTests
{
    [Theory]
    [InlineData("business", 2, 1)]
    [InlineData("private", 1, 1)]
    [InlineData("unregistered", 3, 1)]
    [InlineData("long", 100, 6)]
    public void Should_FitTheLinesOnAsManyPagesAsTheyNeed(string kind, int lines, int pages)
    {
        byte[] pdf = InvoiceDocument.Create(CreateOrder(kind, lines));
        // To look at them, name a folder.
        if (Environment.GetEnvironmentVariable("INVOICE_SAMPLES") is { Length: > 0 } folder)
            File.WriteAllBytes(Path.Combine(folder, $"{kind}.pdf"), pdf);
        string content = Encoding.Latin1.GetString(pdf);
        Assert.StartsWith("%PDF-", content, StringComparison.Ordinal);
        Assert.Equal(pages, Regex.Count(content, @"/Type\s*/Page\b"));
        // Only the letters that are used go in, not the whole fonts.
        Assert.InRange(pdf.Length, 5_000, 150_000);
    }

    [Fact]
    public void Should_WrapBetweenWords_And_InsideAWordThatIsTooLong()
    {
        List<string> lines = PdfDocument.Wrap("Organic carrots from the west\r\n\r\nIE29AIBK93115212345678IE29AIBK93115212345678", 90, 9, false);
        Assert.Equal("Organic carrots", lines[0]);
        Assert.Contains("", lines);
        Assert.Equal("IE29AIBK93115212345678IE29AIBK93115212345678", string.Concat(lines.SkipWhile(line => line.Length > 0)));
        Assert.All(PdfDocument.Wrap(string.Concat(Enumerable.Repeat("🥕", 40)), 90, 9, false), line => Assert.Equal(0, line.Length % 2));
    }

    [Theory]
    [InlineData(1, 5)]
    [InlineData(4, 40)]
    [InlineData(9, 360)]
    public void Should_WaitLongerAfterEachFailedEmail(int attempt, int minutes) =>
        Assert.Equal(TimeSpan.FromMinutes(minutes), InvoiceMailer.WaitAfter(attempt));

    [Fact]
    public void Should_ConfirmTheOrderInTheEmail()
    {
        Order order = CreateOrder("private", 1);
        string body = InvoiceMailer.Body(order, "https://market.example/");
        Assert.Contains("order 10001 with Glenbeg Farm Co-op on 2 July 2026", body);
        Assert.Contains("- Carrots 1, 3 × 5 kg box: €36.90", body);
        Assert.Contains("Total to pay: €49.20, with €9.20 VAT.", body);
        Assert.Contains("by 2 July 2026, and mention INV-000012.", body);
        Assert.Contains("IBAN IE29 AIBK 9311 5212 3456 78", body);
        Assert.Contains($"https://market.example/orders/{order.Id}", body);
        Assert.Contains("Contact Glenbeg Farm Co-op: trade@example.ie or 021 555 0100.", body);

        body = InvoiceMailer.Body(CreateOrder("unregistered", 1), "https://market.example");
        Assert.Contains("You collect it from the seller.", body);
        Assert.Contains("Ask Glenbeg Farm Co-op how they would like to be paid: trade@example.ie or 021 555 0100.", body);
        Assert.DoesNotContain("VAT", body);
    }

    private static Order CreateOrder(string kind, int count)
    {
        var id = Guid.NewGuid();
        bool isPrivate = kind == "private", isRegistered = kind != "unregistered";
        decimal price = isPrivate ? 12.30m : 10m, delivery = isRegistered ? 12.30m : 0;
        OrderTotals totals = OrderTotals.Of(
            Enumerable.Range(1, count).Select(index => (price * 3, isRegistered ? (index % 3 == 0 ? 13.5m : 23m) : (decimal?)null)),
            isPrivate, delivery);
        return new Order
        {
            // 00:30 in Ireland, on the day after.
            Id = id, Number = 10001, PlacedAtUtc = new DateTimeOffset(2026, 7, 1, 23, 30, 0, TimeSpan.Zero),
            BuyerRole = isPrivate ? CommerceRole.Customer : CommerceRole.Retailer, PricesIncludeVat = isPrivate,
            Seller = new Party
            {
                Name = "Glenbeg Farm Co-op", AddressLine1 = "2 Main Street", Town = "Cobh, Co. Cork", Postcode = "P24 A1B2",
                VatNumber = isRegistered ? "IE1234567T" : null, Email = "trade@example.ie", Phone = "021 555 0100"
            },
            Buyer = isPrivate
                ? new Party { Name = "Bríd Ní Chonaill", AddressLine1 = "Patrick Street", Town = "Cork, Co. Cork", Phone = "021 123 4567" }
                : new Party
                {
                    Name = "The Corner Shop and Delicatessen of Ballydehob and Surroundings Limited", AddressLine1 = "14 Shore Road",
                    Town = "Ballydehob, Co. Cork", VatNumber = "IE7654321A", Email = "accounts@corner.example"
                },
            DeliverTo = kind == "unregistered"
                ? null
                : new DeliveryAddress { Name = "Bríd Ní Chonaill", Phone = "021 123 4567", Line1 = "Patrick Street", Town = "Cork", County = "Cork" },
            Reference = isPrivate ? null : "PO 2026/77", Goods = totals.Goods, DeliveryFee = totals.DeliveryFee, Net = totals.Net,
            Vat = totals.Vat, Total = totals.Total,
            Lines =
            [
                .. Enumerable.Range(1, count).Select(index => new OrderLine
                {
                    OrderId = id, Position = index, Name = index == 2 ? "Parsnips, washed and sorted by size, from the fields behind the farm" : $"Carrots {index}",
                    Sku = $"VEG-{index:D3}", Unit = "5 kg box", Quantity = 3, UnitPrice = price,
                    VatRate = isRegistered ? (index % 3 == 0 ? 13.5m : 23m) : null, Total = price * 3
                })
            ],
            Vats = [.. totals.Vats.Select(vat => new OrderVat { OrderId = id, Rate = vat.Rate, Net = vat.Net, Amount = vat.Amount })],
            Invoice = new Invoice
            {
                OrderId = id, Number = 12, IssuedOn = new DateOnly(2026, 7, 2),
                DueOn = isPrivate ? new DateOnly(2026, 7, 2) : new DateOnly(2026, 8, 1), Total = totals.Total,
                PaymentInstructions = isRegistered ? "Bank transfer to Glenbeg Farm Co-op\nIBAN IE29 AIBK 9311 5212 3456 78" : null
            }
        };
    }
}
