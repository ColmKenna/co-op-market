using CoopMarket.Api.Modules.Catalogue;
using CoopMarket.Api.Modules.Commerce;
using CoopMarket.Api.Modules.Commerce.Data;
using CoopMarket.Api.Modules.Ordering.Data;
using CoopMarket.Api.Places;

namespace CoopMarket.Api.Modules.Ordering;

internal sealed class CheckoutOrders(
    Guid memberId, CommerceRole role, VisibleSeller? buyer, PlaceInput input, ContactInput contact,
    IReadOnlyDictionary<Guid, ProductOffer> offers, TimeProvider clock)
{
    public Order Create(
        long number, SellerReview review, VisibleSeller seller, SellerLedger ledger, string? paymentInstructions)
    {
        DateOnly today = Ireland.Today(clock);
        OrderTotals totals = review.Totals!;
        PaymentTerm term = review.Cart.Term!.Value;
        var id = Guid.NewGuid();
        return new Order
        {
            Id = id,
            Number = number,
            CheckoutId = input.CheckoutId,
            BusinessId = seller.Id,
            SellerRole = seller.Role,
            BuyerId = memberId,
            BuyerRole = role,
            PlacedAtUtc = clock.GetUtcNow(),
            Seller = Copy(seller, seller.Phone),
            Buyer = buyer is not null
                ? Copy(buyer, contact.Phone)
                : new Party
                {
                    Name = contact.Name!, Phone = contact.Phone, AddressLine1 = contact.Line1, AddressLine2 = contact.Line2,
                    Town = contact is { Town: { } town, County: { } county } ? $"{town}, Co. {county}" : contact.Town,
                    Postcode = contact.Postcode
                },
            DeliverTo = review.Collects
                ? null
                : new DeliveryAddress
                {
                    Name = contact.Name!, Phone = contact.Phone!, Line1 = contact.Line1!, Line2 = contact.Line2, Town = contact.Town!,
                    County = contact.County!, Postcode = contact.Postcode
                },
            Reference = input.Reference,
            WishedOn = input.WishedOn,
            Term = term,
            PricesIncludeVat = role == CommerceRole.Customer,
            Goods = totals.Goods,
            DeliveryFee = totals.DeliveryFee,
            Net = totals.Net,
            Vat = totals.Vat,
            Total = totals.Total,
            Lines =
            [
                .. review.Cart.Lines.Select((line, index) => new OrderLine
                {
                    OrderId = id, Position = index, ProductId = line.ProductId, Name = line.Name, Sku = offers[line.ProductId].Sku,
                    Unit = line.Unit, Quantity = line.Quantity, UnitPrice = line.UnitPrice!.Value,
                    VatRate = offers[line.ProductId].VatRate, Total = line.Total!.Value,
                    IsFinalSale = role == CommerceRole.Customer && line.IsFinalSale
                })
            ],
            Vats = [.. totals.Vats.Select(vat => new OrderVat { OrderId = id, Rate = vat.Rate, Net = vat.Net, Amount = vat.Amount })],
            Invoice = new Invoice
            {
                OrderId = id, BusinessId = seller.Id, BuyerId = memberId, Number = ++ledger.LastInvoice,
                IssuedOn = today, DueOn = today.AddDays((int)term), LateAfter = today.AddDays((int)term), Total = totals.Total,
                PaymentInstructions = paymentInstructions,
                Status = totals.Total == 0 ? InvoiceStatus.Paid : InvoiceStatus.Unpaid
            }
        };
    }

    private static Party Copy(VisibleSeller business, string? phone) => new()
    {
        Name = business.Name, AddressLine1 = business.AddressLine1, AddressLine2 = business.AddressLine2, Town = business.Place,
        Postcode = business.Postcode, VatNumber = business.VatNumber, Email = business.ContactEmail, Phone = phone
    };
}
