using CoopMarket.Api.Modules.Commerce;
using CoopMarket.Api.Modules.Commerce.Data;
using CoopMarket.Api.Modules.Ordering.Data;
using CoopMarket.Api.Places;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;

namespace CoopMarket.Api.Modules.Ordering;

internal sealed record GroupInvoiceMemberInput(
    Guid MemberId,
    int Quantity,
    string RecipientName,
    string Phone,
    string Line1,
    string? Line2,
    string Town,
    string County,
    string? Postcode,
    string? Reference);

internal sealed record CreateGroupInvoicesInput(
    Guid GroupOrderId,
    Guid GroupId,
    string GroupName,
    Guid BusinessId,
    CommerceRole SellerRole,
    Guid? ProductId,
    string ProductName,
    string ProductSku,
    string ProductUnit,
    decimal? VatRate,
    decimal UnitPrice,
    GroupInvoiceMemberInput[] Members);

internal sealed record CreatedGroupInvoice(
    Guid MemberId,
    Guid OrderId,
    long OrderNumber,
    int InvoiceNumber);

/// <summary>Creates one individual Order and VAT Invoice per committed member of a consolidated buying group order.</summary>
internal sealed class GroupPurchaseInvoicing(
    OrderingDbContext db,
    ICommerceDirectory commerce,
    TimeProvider clock)
{
    public async Task<CreatedGroupInvoice[]> CreateAsync(CreateGroupInvoicesInput input, CancellationToken token)
    {
        if (input.Members.Length == 0)
            return [];

        return await db.Database.CreateExecutionStrategy().ExecuteAsync(async () =>
        {
            db.ChangeTracker.Clear();
            await using IDbContextTransaction transaction = await db.Database.BeginTransactionAsync(token);

            // Idempotency: if invoices already exist for this consolidated group order, return them directly.
            CreatedGroupInvoice[] existing = await db.Orders.AsNoTracking()
                .Where(o => o.GroupOrderId == input.GroupOrderId)
                .OrderBy(o => o.BuyerId)
                .Select(o => new CreatedGroupInvoice(o.BuyerId, o.Id, o.Number, o.Invoice.Number))
                .ToArrayAsync(token);
            if (existing.Length > 0)
                return existing;

            List<VisibleSeller> sellers = await commerce.VisibleSellersAsync([input.BusinessId], token);
            VisibleSeller? seller = sellers.FirstOrDefault(s => s.Role == input.SellerRole) ?? sellers.FirstOrDefault();
            if (seller is null)
                return [];

            SellerLedger ledger = await LockLedgerAsync(input.BusinessId, token);
            // Re-check under the seller ledger lock in case two threads raced to generate invoices.
            CreatedGroupInvoice[] raced = await db.Orders.AsNoTracking()
                .Where(o => o.GroupOrderId == input.GroupOrderId)
                .OrderBy(o => o.BuyerId)
                .Select(o => new CreatedGroupInvoice(o.BuyerId, o.Id, o.Number, o.Invoice.Number))
                .ToArrayAsync(token);
            if (raced.Length > 0)
                return raced;

            GroupInvoiceMemberInput[] members = [.. input.Members.OrderBy(m => m.MemberId)];
            Guid[] memberIds = [.. members.Select(m => m.MemberId).Distinct()];

            CreditSettings? settings = await db.CreditSettings.AsNoTracking()
                .SingleOrDefaultAsync(s => s.BusinessId == input.BusinessId, token);
            Dictionary<Guid, BuyerAccount> existingAccounts = await db.BuyerAccounts
                .Where(a => a.BusinessId == input.BusinessId && memberIds.Contains(a.BuyerId))
                .ToDictionaryAsync(a => a.BuyerId, token);

            long firstNumber = await AllocateNumbersAsync(members.Length, token);
            DateTimeOffset now = clock.GetUtcNow();
            DateOnly today = Ireland.Day(now);
            decimal? effectiveVat = seller.IsNotVatRegistered ? null : input.VatRate;
            string productSku = Truncate(input.ProductSku, 64);
            string productName = Truncate(input.ProductName, 160);
            string productUnit = Truncate(input.ProductUnit, 40);
            string groupName = Truncate(input.GroupName, 120);
            Guid productId = input.ProductId ?? input.GroupId;

            List<CreatedGroupInvoice> created = new(members.Length);
            for (int i = 0; i < members.Length; i++)
            {
                GroupInvoiceMemberInput member = members[i];
                if (!existingAccounts.TryGetValue(member.MemberId, out BuyerAccount? account))
                {
                    account = new BuyerAccount
                    {
                        BusinessId = input.BusinessId,
                        BuyerId = member.MemberId,
                        CreatedAtUtc = now
                    };
                    db.BuyerAccounts.Add(account);
                    existingAccounts[member.MemberId] = account;
                }

                PaymentTerm term = account.Term ?? settings?.PrivateTerm ?? PaymentTerm.DueOnReceipt;
                decimal lineTotal = decimal.Round(member.Quantity * input.UnitPrice, 2, MidpointRounding.AwayFromZero);
                OrderTotals totals = OrderTotals.Of([(lineTotal, effectiveVat)], pricesIncludeVat: true, deliveryFee: 0m);

                Guid orderId = Guid.NewGuid();
                long orderNumber = firstNumber + i;
                int invoiceNumber = ++ledger.LastInvoice;
                DateOnly dueOn = today.AddDays((int)term);
                string? reference = string.IsNullOrWhiteSpace(member.Reference)
                    ? null
                    : Truncate(member.Reference.Trim(), Order.ReferenceLimit);

                var order = new Order
                {
                    Id = orderId,
                    Number = orderNumber,
                    CheckoutId = input.GroupOrderId,
                    GroupOrderId = input.GroupOrderId,
                    GroupName = groupName,
                    BusinessId = input.BusinessId,
                    SellerRole = input.SellerRole,
                    BuyerId = member.MemberId,
                    BuyerRole = CommerceRole.Customer,
                    Status = OrderStatus.Placed,
                    PlacedAtUtc = now,
                    Seller = CopyParty(seller),
                    Buyer = new Party
                    {
                        Name = Truncate(member.RecipientName, 120),
                        Phone = member.Phone,
                        AddressLine1 = Truncate(member.Line1, 120),
                        AddressLine2 = member.Line2 is null ? null : Truncate(member.Line2, 120),
                        Town = Truncate($"{member.Town}, Co. {member.County}", 160),
                        Postcode = member.Postcode
                    },
                    DeliverTo = new DeliveryAddress
                    {
                        Name = Truncate(member.RecipientName, 120),
                        Phone = member.Phone,
                        Line1 = Truncate(member.Line1, 120),
                        Line2 = member.Line2 is null ? null : Truncate(member.Line2, 120),
                        Town = Truncate(member.Town, 120),
                        County = Truncate(member.County, DeliveryAddress.CountyLimit),
                        Postcode = member.Postcode
                    },
                    Reference = reference,
                    Term = term,
                    PricesIncludeVat = true,
                    Goods = totals.Goods,
                    DeliveryFee = totals.DeliveryFee,
                    Net = totals.Net,
                    Vat = totals.Vat,
                    Total = totals.Total,
                    Lines =
                    [
                        new OrderLine
                        {
                            OrderId = orderId,
                            Position = 0,
                            ProductId = productId,
                            Name = productName,
                            Sku = productSku,
                            Unit = productUnit,
                            Quantity = member.Quantity,
                            UnitPrice = input.UnitPrice,
                            VatRate = effectiveVat,
                            Total = lineTotal,
                            IsFinalSale = false
                        }
                    ],
                    Vats = [.. totals.Vats.Select(v => new OrderVat { OrderId = orderId, Rate = v.Rate, Net = v.Net, Amount = v.Amount })],
                    Invoice = new Invoice
                    {
                        OrderId = orderId,
                        BusinessId = input.BusinessId,
                        BuyerId = member.MemberId,
                        Number = invoiceNumber,
                        IssuedOn = today,
                        DueOn = dueOn,
                        LateAfter = dueOn,
                        Total = totals.Total,
                        PaymentInstructions = settings?.PaymentInstructions,
                        Status = totals.Total == 0 ? InvoiceStatus.Paid : InvoiceStatus.Unpaid
                    }
                };
                db.Orders.Add(order);
                db.DocumentEmails.Add(new DocumentEmail
                {
                    Id = Guid.NewGuid(),
                    OrderId = orderId,
                    Kind = DocumentKind.Invoice,
                    DueAtUtc = now
                });
                created.Add(new CreatedGroupInvoice(member.MemberId, orderId, orderNumber, invoiceNumber));
            }

            await db.SaveChangesAsync(token);
            await transaction.CommitAsync(token);
            return [.. created];
        });
    }

    private async Task<SellerLedger> LockLedgerAsync(Guid businessId, CancellationToken token)
    {
        SellerLedger? ledger = (await db.SellerLedgers.FromSql($"""
            SELECT * FROM [ordering].[SellerLedgers] WITH (UPDLOCK, HOLDLOCK)
            WHERE [BusinessId] = {businessId}
            """).ToListAsync(token)).SingleOrDefault();
        if (ledger is null)
        {
            ledger = new SellerLedger { BusinessId = businessId };
            db.SellerLedgers.Add(ledger);
        }
        return ledger;
    }

    private async Task<long> AllocateNumbersAsync(int count, CancellationToken token)
    {
        long[] first = await db.Database.SqlQuery<long>($"""
            DECLARE @first sql_variant;
            EXEC sys.sp_sequence_get_range @sequence_name = N'ordering.OrderNumbers',
                 @range_size = {count}, @range_first_value = @first OUTPUT;
            SELECT CONVERT(bigint, @first) AS [Value];
            """).ToArrayAsync(token);
        return first.Single();
    }

    private static Party CopyParty(VisibleSeller seller) => new()
    {
        Name = seller.Name,
        AddressLine1 = seller.AddressLine1,
        AddressLine2 = seller.AddressLine2,
        Town = seller.Place,
        Postcode = seller.Postcode,
        VatNumber = seller.VatNumber,
        Email = seller.ContactEmail,
        Phone = seller.Phone
    };

    private static string Truncate(string value, int limit) =>
        value.Length <= limit ? value : value[..limit];
}
