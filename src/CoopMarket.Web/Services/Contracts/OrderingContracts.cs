using System.Text.Json.Serialization;

namespace CoopMarket.Web.Services;

/// <summary>What stands in the way of buying a line in the cart. Withdrawn and sold-out lines aren't counted.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<CartProblem>))]
public enum CartProblem
{
    Withdrawn,
    SoldOut,
    ShortStock,
    BelowMinimum
}

/// <param name="PriceSeen">The price that the buyer last saw, if it is different now.</param>
/// <param name="Left">How many are left, if that is fewer than the buyer wants.</param>
/// <param name="IsFinalSale">Whether private customers can't change their mind about it.</param>
public sealed record CartLineDto(
    Guid ProductId, string Name, string Unit, Guid? ImageId, int Quantity, int? MinimumOrderQuantity,
    decimal? UnitPrice, string? VatLabel, decimal? PriceSeen, decimal? Total, CartProblem? Problem, int? Left,
    bool IsFinalSale = false);

/// <param name="Name">Null when the seller doesn't trade any more, or not with this buyer.</param>
/// <param name="IsOnHold">Whether the seller stopped this buyer from placing new orders.</param>
public sealed record CartSellerDto(
    Guid BusinessId, string? Name, CommerceRole? Role, string? ContactEmail, PaymentTerm? Term, bool IsOnHold, CartLineDto[] Lines, decimal Subtotal);

/// <param name="IsExpired">Whether the buyer has to reopen or copy it before they can order.</param>
/// <param name="CanReopen">Whether an expired cart can be reopened. Otherwise it can only be copied.</param>
public sealed record CartDto(
    CartSellerDto[] Sellers, decimal Total, DateTimeOffset? ChangedAtUtc = null, bool IsExpired = false, bool CanReopen = false);

/// <param name="Wanted">How many there were.</param>
/// <param name="Quantity">How many are in the cart now.</param>
public sealed record ChangedCopyDto(string Name, int Wanted, int Quantity);

/// <summary>What came of copying products into the cart.</summary>
/// <param name="Count">How many products were copied.</param>
/// <param name="LeftOut">The products that can't be bought now.</param>
public sealed record CartCopyDto(int Count, string[] LeftOut, ChangedCopyDto[] Changed);

public sealed record CartCountDto(int Count);

/// <summary>When an invoice is due.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<PaymentTerm>))]
public enum PaymentTerm
{
    DueOnReceipt,
    Net7,
    Net14,
    Net30,
    Net60
}

/// <summary>Whether a buyer can order from a seller. A blocked buyer doesn't see the seller's products either.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<BuyerStatus>))]
public enum BuyerStatus
{
    Active,
    OnHold,
    Blocked
}

[JsonConverter(typeof(JsonStringEnumConverter<LimitChoice>))]
public enum LimitChoice
{
    Standard,
    Unlimited,
    Own
}

/// <param name="Name">Null when the buyer left coop-market.</param>
/// <param name="OldestUnpaidOn">When the oldest unpaid invoice was sent.</param>
/// <param name="Term">Null for what the seller set for everyone.</param>
/// <param name="IsAtRisk">Whether an invoice was 30 days late, and something is still overdue.</param>
public sealed record BuyerDto(
    Guid Id, string? Name, PaymentTerm? Term, LimitChoice LimitChoice, decimal? CreditLimit, BuyerStatus Status,
    decimal Owed = 0, int UnpaidInvoices = 0, DateOnly? OldestUnpaidOn = null, bool IsAtRisk = false);

public sealed record CreditDto(
    PaymentTerm BusinessTerm, PaymentTerm PrivateTerm, decimal? CreditLimit, BuyerDto[] Buyers, bool HasMore,
    string? PaymentInstructions = null);

/// <summary>What stands in the way of ordering from one seller.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<CheckoutProblem>))]
public enum CheckoutProblem
{
    Lines,
    OnHold,
    NotForPrivateCustomers,
    CountyNeeded,
    NoDelivery,
    OverCreditLimit
}

public sealed record VatShareDto(decimal Rate, decimal Net, decimal Amount);

/// <param name="Goods">All lines together, with or without VAT like the prices.</param>
/// <param name="DeliveryFee">What the buyer pays for delivery, with VAT.</param>
/// <param name="Net">Goods and delivery without VAT.</param>
/// <param name="Vats">One for each rate. Empty when the seller isn't registered for VAT.</param>
public sealed record OrderTotalsDto(
    decimal Goods, decimal DeliveryFee, decimal Net, decimal Vat, decimal Total, VatShareDto[] Vats);

/// <param name="Counties">Where the seller delivers to.</param>
/// <param name="Totals">Null while something on the lines or about the delivery is still wrong.</param>
/// <param name="CreditLeft">How much more the buyer may owe this seller, when that is too little.</param>
public sealed record SellerReviewDto(
    CartSellerDto Cart, string? Phone, bool CanCollect, bool Collects, string[] Counties, OrderTotalsDto? Totals, DateOnly? DueOn,
    CheckoutProblem? Problem, decimal? CreditLeft);

/// <param name="Fingerprint">Stands for everything the buyer agrees to. Null when it can't be ordered like this.</param>
public sealed record CheckoutReviewDto(
    SellerReviewDto[] Sellers, decimal? Total, bool PricesIncludeVat, bool NeedsBusinessProfile, string? Fingerprint);

public sealed record ContactDto(
    string? Name, string? Phone, string? Line1, string? Line2, string? Town, string? County, string? Postcode);

public sealed record CheckoutContactDto(ContactDto Contact, string[] Counties, CheckoutReviewDto? Review = null);

public sealed record PlaceOrderInput(
    Guid CheckoutId, string? Fingerprint, ContactDto Contact, Guid[] CollectFrom, string? Reference, DateOnly? WishedOn,
    bool SaveContact);

[JsonConverter(typeof(JsonStringEnumConverter<OrderStatus>))]
public enum OrderStatus
{
    Placed,
    Processing,
    Dispatched,
    Delivered,
    Cancelled,
    Completed
}

[JsonConverter(typeof(JsonStringEnumConverter<InvoiceStatus>))]
public enum InvoiceStatus
{
    Unpaid,
    Void,
    PartlyPaid,
    Paid,
    Overdue
}

[JsonConverter(typeof(JsonStringEnumConverter<PaymentMethod>))]
public enum PaymentMethod
{
    BankTransfer,
    Card,
    Cash,
    Cheque,
    Other
}

/// <param name="Notes">Only for the seller.</param>
/// <param name="UndoneAtUtc">When the seller took it back, if they did.</param>
/// <param name="CanUndo">Whether the seller still can.</param>
public sealed record PaymentDto(
    Guid Id, decimal Amount, DateOnly PaidOn, PaymentMethod Method, string? Reference, string? Notes, DateTimeOffset RecordedAtUtc,
    DateTimeOffset? UndoneAtUtc, string? UndoReason, bool CanUndo);

public sealed record CreditNoteDto(Guid Id, int Number, DateOnly IssuedOn, decimal Total, string Reason);

/// <param name="PaidOn">As yyyy-MM-dd.</param>
/// <param name="Notes">Only for the seller.</param>
public sealed record PaymentInput(decimal? Amount, string? PaidOn, PaymentMethod Method, string? Reference, string? Notes);

/// <param name="IsYours">Whether the member bought it. Otherwise they sold it.</param>
/// <param name="OtherName">The seller for the buyer, and the buyer for the seller.</param>
public sealed record OrderSummaryDto(
    Guid Id, long Number, bool IsYours, string OtherName, decimal Total, DateTimeOffset PlacedAtUtc, OrderStatus Status,
    InvoiceStatus InvoiceStatus, DateOnly DueOn, bool IsDisputed = false, bool IsGroupPurchase = false,
    Guid? GroupOrderId = null, string? GroupName = null);

public sealed record ConsolidatedMemberInvoiceDto(
    Guid OrderId, long OrderNumber, int InvoiceNumber, string BuyerName, int Quantity,
    decimal Total, InvoiceStatus InvoiceStatus, DateOnly DueOn, decimal Balance);

public sealed record ConsolidatedGroupOrderDto(
    Guid GroupOrderId, string GroupName, DateTimeOffset PlacedAtUtc, int TotalQuantity,
    decimal TotalValue, int InvoiceCount, ConsolidatedMemberInvoiceDto[] MemberInvoices);

/// <summary>A buyer or seller as they were when the order was placed.</summary>
public sealed record PartyDto(
    string Name, string? AddressLine1, string? AddressLine2, string? Town, string? Postcode, string? VatNumber, string? Email,
    string? Phone);

public sealed record OrderLineDto(
    string Name, string Sku, string Unit, int Quantity, decimal UnitPrice, decimal? VatRate, decimal Total, int Position = 0,
    bool IsFinalSale = false, bool IsWithdrawn = false, bool CanWithdraw = false);

/// <param name="PaymentInstructions">Null when the seller gave none.</param>
/// <param name="Balance">What is left to pay. Below zero when the seller has to pay something back.</param>
public sealed record InvoiceDto(
    int Number, DateOnly IssuedOn, DateOnly DueOn, InvoiceStatus Status, string? PaymentInstructions = null,
    decimal Paid = 0, decimal Credited = 0, decimal Balance = 0, bool IsDisputed = false)
{
    /// <summary>Whether something is left to pay.</summary>
    [JsonIgnore]
    public bool IsOpen => Status is InvoiceStatus.Unpaid or InvoiceStatus.PartlyPaid or InvoiceStatus.Overdue;
}

public sealed record InvoiceCountDto(InvoiceStatus Status, int Count);

/// <param name="InvoiceCounts">How many invoices the whole list has with each status, whatever the filters are.</param>
public sealed record OrderPageDto(
    OrderSummaryDto[] Orders, bool HasMore, InvoiceCountDto[]? InvoiceCounts = null,
    ConsolidatedGroupOrderDto[]? GroupOrders = null);

/// <param name="Received">Whether to list what the member sold, instead of what they bought.</param>
/// <param name="Search">An order number, or a part of the other side's name.</param>
public sealed record OrderFilter(
    bool Received, string? Search, OrderStatus? Status, InvoiceStatus? Invoice, DateOnly? From, DateOnly? To);

public sealed record OrderStepDto(OrderStatus Status, DateTimeOffset AtUtc);

/// <param name="ExpectedOn">Needed to send it, as yyyy-MM-dd.</param>
/// <param name="Reason">Needed to cancel it.</param>
public sealed record OrderProgressInput(
    OrderStatus Status, string? ExpectedOn = null, string? Courier = null, string? Tracking = null, string? Reason = null);

public sealed record DisputeMessageDto(bool IsYours, string Text, DateTimeOffset SentAtUtc);

/// <param name="IsClosedByBuyer">Otherwise it closed because nobody wrote for a while.</param>
/// <param name="ClosesOn">The first day on which it can close because nobody writes.</param>
/// <param name="Messages">The first one says what is wrong.</param>
public sealed record DisputeDto(
    DateTimeOffset OpenedAtUtc, DateTimeOffset? ClosedAtUtc, bool IsClosedByBuyer, DateOnly ClosesOn, DisputeMessageDto[] Messages);

/// <summary>The buyer changed their mind about some or all of an order.</summary>
/// <param name="SettleBy">By when the buyer sends the goods back, and the seller pays the money back.</param>
public sealed record WithdrawalDto(DateTimeOffset AtUtc, DateOnly SettleBy);

/// <summary>What a rating from an order is about.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<RatingTopic>))]
public enum RatingTopic
{
    Goods,
    Delivery,
    Communication,
    Payment
}

/// <param name="Average">Out of 5, to one decimal.</param>
public sealed record RatingSummaryDto(int Count, decimal Average);

/// <summary>A rating from an order. It doesn't say who wrote it.</summary>
/// <param name="By">The role in which the author bought or sold.</param>
/// <param name="Month">The first day of the month in which the order completed.</param>
public sealed record RatingDto(Guid Id, int Stars, string? Text, RatingTopic[] Topics, CommerceRole By, DateOnly Month);

/// <param name="Summary">Of every rating, or null when there are none.</param>
public sealed record RatingPageDto(RatingSummaryDto? Summary, RatingDto[] Ratings, bool HasMore);

/// <summary>What the member thinks of the other side of an order.</summary>
/// <param name="IsRemoved">Whether a moderator removed it.</param>
public sealed record OwnRatingDto(int Stars, string? Text, RatingTopic[] Topics, bool IsRemoved = false);

/// <param name="RateUntil">Until when both sides can rate each other, once the order is complete.</param>
/// <param name="CanRate">Whether the member still can.</param>
/// <param name="Rating">What the member thinks of the other side, if they said so.</param>
/// <param name="BuyerRating">What sellers think of the buyer. Only for the seller.</param>
/// <param name="AnswerUntil">Until when the buyer can say that something is wrong, once it was delivered.</param>
/// <param name="BuyerId">Only for the seller.</param>
/// <param name="Steps">Every status after it was placed.</param>
/// <param name="ExpectedOn">When it arrives, or from when the buyer can collect it.</param>
/// <param name="DeliverTo">Null when the buyer collects it.</param>
public sealed record OrderDto(
    Guid Id, long Number, bool IsYours, OrderStatus Status, DateTimeOffset PlacedAtUtc, Guid? BuyerId, PartyDto Seller, PartyDto Buyer,
    ContactDto? DeliverTo, string? Reference, DateOnly? WishedOn, PaymentTerm Term, bool PricesIncludeVat, decimal Goods,
    decimal DeliveryFee, decimal Net, decimal Vat, decimal Total, OrderLineDto[] Lines, VatShareDto[] Vats, InvoiceDto Invoice,
    OrderStepDto[] Steps, DateOnly? ExpectedOn = null, string? Courier = null, string? Tracking = null, string? CancelReason = null,
    PaymentDto[]? Payments = null, CreditNoteDto[]? CreditNotes = null, bool CanConfirm = false, bool CanDispute = false,
    bool CanWithdraw = false, DateOnly? AnswerUntil = null, WithdrawalDto[]? Withdrawals = null, DisputeDto? Dispute = null,
    DateOnly? RateUntil = null, bool CanRate = false, OwnRatingDto? Rating = null, RatingSummaryDto? BuyerRating = null,
    bool IsGroupPurchase = false, Guid? GroupOrderId = null, string? GroupName = null);

/// <param name="WaitingCount">How many orders the seller has yet to start on.</param>
/// <param name="Waiting">The oldest of them.</param>
/// <param name="Revenue">Of this month so far, without VAT.</param>
/// <param name="RevenueBefore">Of last month up to the same day, without VAT.</param>
public sealed record SalesDto(
    int WaitingCount, OrderSummaryDto[] Waiting, decimal Revenue, decimal RevenueBefore, BestSellerDto[] BestSellers);

public sealed record BestSellerDto(string Name, int Quantity);

/// <summary>What an order needs from a member.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<OrderTask>))]
public enum OrderTask
{
    Pay,
    Answer,
    Send,
    Confirm
}

public sealed record PendingOrderDto(OrderTask Task, OrderSummaryDto Order);

/// <param name="Pending">The most urgent orders that need something from the member, the most urgent first.</param>
/// <param name="OnItsWay">The order that was sent to them last.</param>
public sealed record PurchasesDto(int PendingCount, PendingOrderDto[] Pending, OrderSummaryDto? OnItsWay);

/// <param name="County">Where these wholesalers deliver. Null when nobody knows where the member is.</param>
public sealed record SuggestedWholesalersDto(string? County, SuggestedWholesalerDto[] Wholesalers,
    DashboardCategoryDto[]? Categories = null, DashboardCategoryDto[]? FrequentCategories = null,
    CategoryBranchDto[]? Branches = null);

public sealed record SuggestedWholesalerDto(Guid Id, string Name, string Place, int Products, RatingSummaryDto? Rating);

public sealed record CategoryBranchDto(Guid Id, string Name, DashboardCategoryDto[] Children);

public sealed record DashboardCategoryDto(Guid Id, string Name, int ProductCount);

public sealed record DashboardPickDto(
    Guid Id, string Name, Guid ImageId, string SellerName, decimal UnitPrice, string VatLabel, string Unit);

public sealed record DashboardRetailerDto(Guid Id, string Name, string Place, int Products, RatingSummaryDto? Rating);

public sealed record CustomerUpdateDto(Guid Id, string Name, string SellerName, DateOnly ListedOn,
    decimal UnitPrice, string Unit, string VatLabel, DateOnly? SaleUntil);

public sealed record CustomerNewsPageDto(CustomerUpdateDto[] Items, bool HasMore);

public sealed record GroupActionDto(Guid Id, string Name, string Action, DateOnly? DueOn);
public sealed record GroupInitiationPromptDto(Guid CategoryId, string CategoryName, string Scope,
    int InterestedBuyers, string Reason);
public sealed record CustomerGroupsDto(int PendingCount, GroupActionDto[] Pending, BuyingGroupDto[] Suggested,
    GroupInitiationPromptDto? InitiationPrompt = null);

public sealed record CustomerDashboardDto(
    PurchasesDto Purchases, int OrderCount, string? County,
    DashboardCategoryDto[] Categories, DashboardPickDto[] Picks, DashboardRetailerDto[] Retailers,
    CustomerUpdateDto[]? News = null, DashboardCategoryDto[]? FrequentCategories = null,
    CategoryBranchDto[]? Branches = null, CustomerGroupsDto? BuyingGroups = null);
