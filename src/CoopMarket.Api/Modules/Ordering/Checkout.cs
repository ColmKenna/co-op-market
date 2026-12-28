using System.Data.Common;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;
using CoopMarket.Api.Modules.Alerts;
using CoopMarket.Api.Modules.Alerts.Data;
using CoopMarket.Api.Modules.Catalogue;
using CoopMarket.Api.Modules.Commerce;
using CoopMarket.Api.Modules.Commerce.Data;
using CoopMarket.Api.Modules.Ordering.Data;
using CoopMarket.Api.Places;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;

namespace CoopMarket.Api.Modules.Ordering;

/// <summary>What stands in the way of ordering from one seller.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<CheckoutProblem>))]
internal enum CheckoutProblem
{
    /// <summary>One of the lines says what is wrong.</summary>
    Lines,

    /// <summary>The seller put this buyer's account on hold.</summary>
    OnHold,

    /// <summary>The seller gives no phone number, which private customers are entitled to.</summary>
    NotForPrivateCustomers,

    /// <summary>The cost of delivery depends on a county that the buyer has yet to choose.</summary>
    CountyNeeded,

    /// <summary>The seller doesn't deliver to that county.</summary>
    NoDelivery,

    /// <summary>The buyer would owe the seller more than the seller allows.</summary>
    OverCreditLimit
}

/// <summary>What the order from one seller would be.</summary>
/// <param name="Counties">Where the seller delivers to.</param>
/// <param name="Totals">Null while something on the lines or about the delivery is still wrong.</param>
/// <param name="CreditLeft">How much more the buyer may owe this seller, when that is too little.</param>
internal sealed record SellerReview(
    CartSellerView Cart, string? Phone, bool CanCollect, bool Collects, string[] Counties, OrderTotals? Totals, DateOnly? DueOn,
    CheckoutProblem? Problem, decimal? CreditLeft);

/// <param name="NeedsBusinessProfile">Whether the buyer first has to complete the profile that their invoices need.</param>
/// <param name="Fingerprint">
///     Stands for everything that the buyer agrees to. Null when it can't be ordered like this. Send it back to order.
/// </param>
internal sealed record CheckoutReview(
    SellerReview[] Sellers, decimal? Total, bool PricesIncludeVat, bool NeedsBusinessProfile, string? Fingerprint);

/// <param name="County">Where it goes, or null when that isn't known yet.</param>
/// <param name="CollectFrom">The sellers that the buyer collects from.</param>
internal sealed record ReviewInput(string? County, Guid[]? CollectFrom);

internal sealed record ContactInput(
    string? Name, string? Phone, string? Line1, string? Line2, string? Town, string? County, string? Postcode);

internal sealed record PlaceInput(
    Guid CheckoutId, string? Fingerprint, ContactInput Contact, Guid[]? CollectFrom, string? Reference, DateOnly? WishedOn,
    bool SaveContact);

internal enum PlaceResult
{
    /// <summary>Also the answer when the same page was sent before.</summary>
    Placed,

    /// <summary>It isn't what the buyer looked at any more. Nothing was ordered.</summary>
    Changed,
    AddressRequired
}

/// <summary>Turns a cart into one order and one invoice for each seller, all of them or none.</summary>
internal sealed class Checkout(
    OrderingDbContext db, Carts carts, BuyerAccounts accounts, ICatalogueDirectory catalogue, ICommerceDirectory commerce,
    AlertSender<OrderingDbContext> alerts, TimeProvider clock)
{
    public async Task<CheckoutReview> ReviewAsync(Guid memberId, CommerceRole role, ReviewInput input, CancellationToken token)
    {
        CartLine[] lines = await FindLinesAsync(memberId, role, token);
        Dictionary<Guid, ProductOffer> offers = lines.Length == 0
            ? []
            : await catalogue.FindOffersAsync(Quantities(lines), memberId, role, token);
        return (await ReviewAsync(lines, offers, memberId, role, input, token)).Review;
    }

    internal async Task<bool> NeedsDeliveryAsync(Guid memberId, CommerceRole role, Guid[]? collectFrom, CancellationToken token)
    {
        Guid[] ids = await carts.ActiveLines(memberId, role).Select(line => line.BusinessId).Distinct().ToArrayAsync(token);
        if (ids.Any(id => collectFrom?.Contains(id) != true))
            return true;
        var delivery = await catalogue.FindDeliveryAsync(ids, token);
        return ids.Any(id => delivery.GetValueOrDefault(id)?.Collection != true);
    }

    /// <param name="contact">Checked with <see cref="ContactRules" />.</param>
    public async Task<PlaceResult> PlaceAsync(
        Guid memberId, CommerceRole role, PlaceInput input, ContactInput contact, CancellationToken token)
    {
        PlaceResult result = await db.Database.CreateExecutionStrategy().ExecuteAsync(async () =>
        {
            db.ChangeTracker.Clear();
            await using IDbContextTransaction transaction = await db.Database.BeginTransactionAsync(token);
            // Two windows with the same cart, or a button pressed twice, wait for each other here.
            await db.Database.ExecuteSqlAsync(
                $"SELECT 1 FROM [ordering].[Carts] WITH (UPDLOCK) WHERE [MemberId] = {memberId} AND [Role] = {(int)role}", token);
            if (await db.Orders.AnyAsync(
                    order => order.BuyerId == memberId && order.CheckoutId == input.CheckoutId, token))
                return PlaceResult.Placed;

            CartLine[] lines = await FindLinesAsync(memberId, role, token);
            Dictionary<Guid, int> quantities = Quantities(lines);
            Dictionary<Guid, SellerLedger> ledgers = await LockLedgersAsync(
                [.. lines.Select(line => line.BusinessId).Distinct()], token);
            Guid[] sellerIds = [.. ledgers.Keys];
            Dictionary<Guid, string?> instructions = await db.CreditSettings
                .Where(settings => sellerIds.Contains(settings.BusinessId))
                .ToDictionaryAsync(settings => settings.BusinessId, settings => settings.PaymentInstructions, token);
            DbTransaction shared = transaction.GetDbTransaction();
            Dictionary<Guid, ProductOffer> offers = await catalogue.LockOffersAsync(shared, quantities, memberId, role, token);
            (CheckoutReview review, CartContents contents, VisibleSeller? buyer) = await ReviewAsync(
                lines, offers, memberId, role, new ReviewInput(contact.County, input.CollectFrom), token);
            if (review.Sellers.Any(seller => !seller.Collects) &&
                (contact.Line1 is null || contact.Town is null || contact.County is null))
                return PlaceResult.AddressRequired;
            if (review.Fingerprint is null || review.Fingerprint != input.Fingerprint)
                return PlaceResult.Changed;

            long firstNumber = await AllocateNumbersAsync(review.Sellers.Length, token);
            Order[] orders =
            [
                .. review.Sellers.Select((seller, index) => Create(firstNumber + index,
                    seller, contents.Known[seller.Cart.BusinessId], offers, ledgers[seller.Cart.BusinessId], memberId, role, buyer,
                    input, contact, instructions.GetValueOrDefault(seller.Cart.BusinessId)))
            ];
            foreach (Order order in orders)
            {
                db.Orders.Add(order);
                db.DocumentEmails.Add(new DocumentEmail
                {
                    Id = Guid.NewGuid(), OrderId = order.Id, Kind = DocumentKind.Invoice, DueAtUtc = order.PlacedAtUtc
                });
            }

            await AddBuyerAccountsAsync(sellerIds, memberId, token);
            if (input.SaveContact)
                await SaveContactAsync(memberId, role, contact, token);

            Dictionary<Guid, Guid> owners = await commerce.FindOwnersAsync(sellerIds, token);
            db.OutgoingAlerts.AddRange(orders.Select(order => new OutgoingAlert
            {
                MemberId = owners[order.BusinessId], Kind = AlertKind.OrderReceived, SubjectId = order.Id, ActorId = memberId,
                Title = $"order {order.Number}, €{order.Total:F2}", CreatedAtUtc = order.PlacedAtUtc
            }));
            await db.SaveChangesAsync(token);
            await catalogue.ReserveAsync(shared, quantities, owners, token);
            await EmptyCartAsync(memberId, role, token);
            await transaction.CommitAsync(token);
            return PlaceResult.Placed;
        });

        if (result == PlaceResult.Placed)
        {
            await alerts.DeliverAsync(token);
            await catalogue.DeliverAlertsAsync(token);
        }

        return result;
    }

    private Task<CartLine[]> FindLinesAsync(Guid memberId, CommerceRole role, CancellationToken token) =>
        carts.ActiveLines(memberId, role).AsNoTracking()
            .OrderBy(line => line.AddedAtUtc).ThenBy(line => line.ProductId)
            .ToArrayAsync(token);

    private static Dictionary<Guid, int> Quantities(CartLine[] lines) =>
        lines.ToDictionary(line => line.ProductId, line => line.Quantity);

    private async Task<(CheckoutReview Review, CartContents Contents, VisibleSeller? Buyer)> ReviewAsync(
        CartLine[] lines, Dictionary<Guid, ProductOffer> offers, Guid memberId, CommerceRole role, ReviewInput input,
        CancellationToken token)
    {
        CartContents contents = await carts.DescribeAsync(lines, offers, memberId, role, token);
        Guid[] sellerIds = [.. contents.Known.Keys];
        Dictionary<Guid, DeliveryOffer> deliveries = await catalogue.FindDeliveryAsync(sellerIds, token);
        Dictionary<Guid, decimal> owed = await accounts.FindOwedAsync(sellerIds, memberId, token);
        VisibleSeller? buyer = role is CommerceRole.Wholesaler or CommerceRole.Retailer
            ? await FindOwnBusinessAsync(memberId, role, token)
            : null;
        bool needsProfile = role is CommerceRole.Wholesaler or CommerceRole.Retailer && buyer is null;
        SellerReview[] sellers =
        [
            .. contents.Sellers.Select(seller => Review(
                seller, contents.Known.GetValueOrDefault(seller.BusinessId), offers,
                deliveries.GetValueOrDefault(seller.BusinessId) ?? new DeliveryOffer(false, new Dictionary<string, decimal>()),
                contents.Terms.GetValueOrDefault(seller.BusinessId), owed.GetValueOrDefault(seller.BusinessId), role, input))
        ];
        decimal? total = sellers.Length > 0 && sellers.All(seller => seller.Totals is not null)
            ? sellers.Sum(seller => seller.Totals!.Total)
            : null;
        bool canPlace = total is not null && !needsProfile && sellers.All(seller => seller.Problem is null);
        return (
            new CheckoutReview(
                sellers, total, role == CommerceRole.Customer, needsProfile, canPlace ? Fingerprint(sellers, input) : null),
            contents, buyer);
    }

    private SellerReview Review(
        CartSellerView cart, VisibleSeller? seller, Dictionary<Guid, ProductOffer> offers, DeliveryOffer delivery, TradeTerms? terms,
        decimal owed, CommerceRole role, ReviewInput input)
    {
        bool collects = delivery.Collection && input.CollectFrom?.Contains(cart.BusinessId) == true;
        string[] counties = [.. delivery.Fees.Keys.Order(StringComparer.Ordinal)];
        decimal? fee = collects ? 0
            : input.County is { } county && delivery.Fees.TryGetValue(county, out decimal amount) ? amount
            : null;
        if (seller is null || terms is null || cart.Lines.Any(line => line.Problem is not null))
            return Answer(CheckoutProblem.Lines);
        if (terms.Status == BuyerStatus.OnHold)
            return Answer(CheckoutProblem.OnHold);
        if (role == CommerceRole.Customer && seller.Phone is null)
            return Answer(CheckoutProblem.NotForPrivateCustomers);
        if (fee is not { } delivers)
            return Answer(input.County is null && counties.Length > 0 ? CheckoutProblem.CountyNeeded : CheckoutProblem.NoDelivery);

        OrderTotals totals = OrderTotals.Of(
            cart.Lines.Select(line => (line.Total!.Value, offers[line.ProductId].VatRate)), role == CommerceRole.Customer, delivers);
        DateOnly due = Ireland.Today(clock).AddDays((int)terms.Term);
        return terms.CreditLimit is { } limit && owed + totals.Total > limit
            ? Answer(CheckoutProblem.OverCreditLimit, totals, due, Math.Max(0, limit - owed))
            : Answer(null, totals, due);

        SellerReview Answer(CheckoutProblem? problem, OrderTotals? totals = null, DateOnly? due = null, decimal? creditLeft = null) =>
            new(cart, seller?.Phone, delivery.Collection, collects, counties, totals, due, problem, creditLeft);
    }

    /// <summary>Changes when anything changes that the buyer would want to know before they pay for it.</summary>
    private static string Fingerprint(SellerReview[] sellers, ReviewInput input) =>
        Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(new
        {
            County = sellers.All(seller => seller.Collects) ? null : input.County,
            Sellers = sellers.Select(seller => new
            {
                seller.Cart.BusinessId, seller.Cart.Name, seller.Cart.Term, seller.Collects, seller.Totals,
                Lines = seller.Cart.Lines.Select(line => new { line.ProductId, line.Name, line.Unit, line.Quantity, line.UnitPrice, line.IsFinalSale })
            })
        })));

    private async Task<VisibleSeller?> FindOwnBusinessAsync(Guid memberId, CommerceRole role, CancellationToken token) =>
        await commerce.FindBusinessAsync(memberId, token) is { } business
            ? (await commerce.VisibleSellersAsync([business.Id], token)).FirstOrDefault(own => own.Role == role)
            : null;

    /// <summary>Locks one seller after the other, in the same order for everyone, so that no two orders wait for each other.</summary>
    private async Task<Dictionary<Guid, SellerLedger>> LockLedgersAsync(Guid[] businessIds, CancellationToken token)
    {
        if (businessIds.Length == 0)
            return [];

        // Drive the loop join from the same ordered GUIDs as the product locks. HOLDLOCK protects absent keys.
        string json = JsonSerializer.Serialize(businessIds.Order());
        var ledgers = await db.SellerLedgers.FromSql($"""
            SELECT ledger.*
            FROM (SELECT TOP (2147483647) CONVERT(uniqueidentifier, [value]) AS Id
                  FROM OPENJSON({json}) ORDER BY CONVERT(int, [key])) AS batch
            INNER JOIN [ordering].[SellerLedgers] AS ledger WITH (UPDLOCK, HOLDLOCK)
              ON ledger.BusinessId = batch.Id
            OPTION (MAXDOP 1, LOOP JOIN, FORCE ORDER)
            """).ToDictionaryAsync(ledger => ledger.BusinessId, token);
        foreach (Guid id in businessIds.Where(id => !ledgers.ContainsKey(id)))
        {
            var ledger = new SellerLedger { BusinessId = id };
            db.SellerLedgers.Add(ledger);
            ledgers.Add(id, ledger);
        }
        return ledgers;
    }

    private async Task<long> AllocateNumbersAsync(int count, CancellationToken token)
    {
        // Order numbers may have gaps. Per-seller invoice numbers still come from the locked ledger.
        long[] first = await db.Database.SqlQuery<long>($"""
            DECLARE @first sql_variant;
            EXEC sys.sp_sequence_get_range @sequence_name = N'ordering.OrderNumbers',
                 @range_size = {count}, @range_first_value = @first OUTPUT;
            SELECT CONVERT(bigint, @first) AS [Value];
            """).ToArrayAsync(token);
        return first.Single();
    }

    private Order Create(
        long number, SellerReview review, VisibleSeller seller, Dictionary<Guid, ProductOffer> offers, SellerLedger ledger, Guid memberId,
        CommerceRole role, VisibleSeller? buyer, PlaceInput input, ContactInput contact, string? paymentInstructions)
    {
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
                IssuedOn = Ireland.Today(clock), DueOn = Ireland.Today(clock).AddDays((int)term), LateAfter = Ireland.Today(clock).AddDays((int)term), Total = totals.Total,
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

    /// <summary>From the first order on, the seller finds the buyer in their list and can set terms for them.</summary>
    private async Task AddBuyerAccountsAsync(Guid[] businessIds, Guid memberId, CancellationToken token)
    {
        Guid[] known = await db.BuyerAccounts
            .Where(account => account.BuyerId == memberId && businessIds.Contains(account.BusinessId))
            .Select(account => account.BusinessId).ToArrayAsync(token);
        DateTimeOffset now = clock.GetUtcNow();
        db.BuyerAccounts.AddRange(businessIds.Except(known)
            .Select(id => new BuyerAccount { BusinessId = id, BuyerId = memberId, CreatedAtUtc = now }));
    }

    private async Task SaveContactAsync(Guid memberId, CommerceRole role, ContactInput contact, CancellationToken token)
    {
        SavedAddress? saved = await db.SavedAddresses.SingleOrDefaultAsync(
            address => address.MemberId == memberId && address.Role == role, token);
        if (saved is null)
        {
            saved = new SavedAddress { MemberId = memberId, Role = role, Name = contact.Name!, Phone = contact.Phone! };
            db.SavedAddresses.Add(saved);
        }

        saved.Name = contact.Name!;
        saved.Phone = contact.Phone!;
        saved.Line1 = contact.Line1;
        saved.Line2 = contact.Line2;
        saved.Town = contact.Town;
        saved.County = contact.County;
        saved.Postcode = contact.Postcode;
    }

    private async Task EmptyCartAsync(Guid memberId, CommerceRole role, CancellationToken token)
    {
        IQueryable<Cart> cart = db.Carts.Where(own => own.MemberId == memberId && own.Role == role);
        await db.CartLines.Where(line => cart.Any(own => own.Id == line.CartId)).ExecuteDeleteAsync(token);
        DateTimeOffset now = clock.GetUtcNow();
        await cart.ExecuteUpdateAsync(update => update.SetProperty(own => own.ChangedAtUtc, now), token);
    }
}
