using System.Text.Json.Serialization;

namespace CoopMarket.Api.Modules.Exchanges.Data;

/// <summary>How an exchange stands. The numbers are stored, so don't change them.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<ExchangeStatus>))]
public enum ExchangeStatus
{
    /// <summary>The two members haven't agreed terms yet.</summary>
    Arranging = 0,

    /// <summary>Both members accepted the same terms.</summary>
    Agreed = 1,

    /// <summary>One of them ended it before they agreed.</summary>
    Abandoned = 2,

    /// <summary>One of them ended it after they agreed, and said why.</summary>
    Cancelled = 3,

    /// <summary>Both confirmed that a lent item changed hands. It stays so until it is returned.</summary>
    OnLoan = 4,

    /// <summary>Both confirmed that produce was collected, or the owner confirmed that a lent item is back.</summary>
    Completed = 5,

    /// <summary>The owner said, after a claim, that a lent item isn't coming back.</summary>
    NotReturned = 6
}

/// <summary>What two members arrange after the owner said yes to a request.</summary>
internal sealed class Exchange
{
    public const int ReasonMaxLength = 500;

    /// <summary>The same as the request's, because each accepted request opens one exchange.</summary>
    public required Guid Id { get; init; }

    public ListingRequest Request { get; init; } = null!;
    public ExchangeStatus Status { get; set; }

    /// <summary>The message with the terms that wait for the other member's answer, or null.</summary>
    public Guid? ProposalId { get; set; }

    /// <summary>The message with the terms that apply, or null until both accept some.</summary>
    public Guid? AgreedId { get; set; }

    public SharingPayment? Payment { get; set; }
    public bool AwaitingPayment => Payment is { PaidAtUtc: null };

    /// <summary>What goes back to the seeker. Only loaded where it is needed.</summary>
    public List<SharingRefund> Refunds { get; init; } = [];

    public DateTimeOffset? AgreedAtUtc { get; set; }
    public Guid? ClosedById { get; set; }
    public DateTimeOffset? ClosedAtUtc { get; set; }
    public string? CloseReason { get; set; }

    /// <summary>Whether it ended because one of the members was suspended.</summary>
    public bool WasMemberUnavailable { get; set; }

    /// <summary>The suspension that the other member of a loan was told about last, or null.</summary>
    public Guid? ToldOfSuspensionId { get; set; }

    /// <summary>How they want to hand it over, or null. It binds nobody: it changed hands once both confirm so.</summary>
    public HandoverPlan? HandoverPlan { get; set; }

    /// <summary>When each member confirmed that it changed hands. New terms clear both.</summary>
    public DateTimeOffset? SharerConfirmedAtUtc { get; private set; }

    /// <inheritdoc cref="SharerConfirmedAtUtc" />
    public DateTimeOffset? SeekerConfirmedAtUtc { get; private set; }

    /// <summary>The last day of the loan, in Ireland. Null until a lent item has changed hands.</summary>
    public DateOnly? DueOn { get; private set; }

    /// <summary>The later last day that the seeker asks for, or null when nothing waits for the owner's answer.</summary>
    public DateOnly? AskedDueOn { get; set; }

    /// <summary>The day to remind the seeker, or null once that is done or when there is no need.</summary>
    public DateOnly? RemindOn { get; set; }

    /// <summary>When the owner confirmed that the item is back, or null.</summary>
    public DateTimeOffset? ReturnedAtUtc { get; private set; }

    /// <summary>The claim that isn't settled yet, or null. Until it is, neither member can write a review or delete their account.</summary>
    public Guid? OpenClaimId { get; set; }

    /// <summary>Whether both members were told that the loan is overdue.</summary>
    public bool IsOverdueAlertSent { get; set; }

    /// <summary>Whether the listing still has to follow a change of <see cref="Status" />. Saved with that change, so it can't be forgotten.</summary>
    public bool MustUpdateListing { get; set; }

    /// <summary>Changes with every save, so that accepting and cancelling at the same moment can't both count.</summary>
    public byte[] Version { get; init; } = [];

    /// <summary>Whether the members can still agree other terms, or end it.</summary>
    public bool IsBeforeHandover => Status is ExchangeStatus.Arranging or ExchangeStatus.Agreed;

    /// <summary>Whether the members still have something to arrange.</summary>
    public bool IsOpen => IsBeforeHandover || Status == ExchangeStatus.OnLoan;

    /// <summary>Whether the members can still write to each other.</summary>
    public bool CanTalk => IsOpen || OpenClaimId is not null;

    /// <summary>Whether the members can review each other.</summary>
    public bool CanReview => Status is ExchangeStatus.Completed or ExchangeStatus.NotReturned && OpenClaimId is null;

    /// <summary>Whether a loan's last day has passed.</summary>
    public bool IsOverdue(DateOnly today) => Status == ExchangeStatus.OnLoan && DueOn < today;

    public DateTimeOffset? ConfirmedAtUtc(Guid memberId) =>
        memberId == Request.SharerId ? SharerConfirmedAtUtc : SeekerConfirmedAtUtc;

    /// <summary>Applies the terms that both members accepted now.</summary>
    public bool Agree(ExchangeMessage proposal, DateTimeOffset now)
    {
        if (ProposalId != proposal.Id || !IsBeforeHandover)
            return false;

        // A checkout already issued for this amount can still settle. Date changes are safe.
        if (Payment?.GrossCents != proposal.AmountCents)
        {
            if (Payment?.SessionId is not null)
                return false;
            Payment = proposal.AmountCents is { } amount
                ? new SharingPayment { GrossCents = amount, PlatformShareCents = proposal.PlatformShareCents ?? 0 }
                : null;
        }

        Status = ExchangeStatus.Agreed;
        ProposalId = null;
        AgreedId = proposal.Id;
        AgreedAtUtc = now;
        SharerConfirmedAtUtc = SeekerConfirmedAtUtc = null;
        return true;
    }

    /// <summary>Records whether a member says that it changed hands. Call <see cref="HandOver" /> once both do.</summary>
    /// <returns>Whether both do now.</returns>
    public bool Confirm(Guid memberId, DateTimeOffset? confirmedAt)
    {
        if (memberId == Request.SharerId)
            SharerConfirmedAtUtc = confirmedAt;
        else
            SeekerConfirmedAtUtc = confirmedAt;
        return SharerConfirmedAtUtc is not null && SeekerConfirmedAtUtc is not null;
    }

    /// <summary>Starts the loan, or completes the exchange when nothing comes back.</summary>
    /// <param name="returnBy">The agreed return date, or null for produce.</param>
    /// <param name="today">The date in Ireland.</param>
    public void HandOver(DateOnly? returnBy, DateOnly today)
    {
        Status = returnBy is null ? ExchangeStatus.Completed : ExchangeStatus.OnLoan;
        ProposalId = null;
        MustUpdateListing = true;
        if (returnBy is { } due)
            Extend(due, today);
    }

    /// <summary>Sets a loan's last day, and forgets what the seeker asked for, and any reminder or overdue alert for the day before.</summary>
    /// <param name="due">The new last day.</param>
    /// <param name="today">The date in Ireland.</param>
    public void Extend(DateOnly due, DateOnly today)
    {
        DueOn = due;
        AskedDueOn = null;
        RemindOn = ReminderFor(today, due);
        IsOverdueAlertSent = false;
    }

    /// <summary>Closes the loan, because the item is back.</summary>
    public void Return(DateTimeOffset now)
    {
        Status = ExchangeStatus.Completed;
        ReturnedAtUtc = now;
        AskedDueOn = null;
        RemindOn = null;
        MustUpdateListing = true;
    }

    /// <summary>Closes the loan, because the item isn't coming back.</summary>
    public void GiveUp(DateTimeOffset now)
    {
        Status = ExchangeStatus.NotReturned;
        ClosedAtUtc = now;
        AskedDueOn = null;
        RemindOn = null;
        MustUpdateListing = true;
    }

    /// <summary>Two days before the end, or on the last day of a loan of three days or less. None when it ends today.</summary>
    public static DateOnly? ReminderFor(DateOnly today, DateOnly due) =>
        (due.DayNumber - today.DayNumber) switch
        {
            <= 0 => null,
            <= 3 => due,
            _ => due.AddDays(-2)
        };

    /// <summary>Ends the exchange.</summary>
    /// <param name="memberId">Who ends it, or null when a moderator removed the listing or an administrator suspended one of the members.</param>
    /// <param name="reason">Why, or null.</param>
    /// <param name="now">The time.</param>
    public void Close(Guid? memberId, string? reason, DateTimeOffset now)
    {
        Status = Status == ExchangeStatus.Agreed ? ExchangeStatus.Cancelled : ExchangeStatus.Abandoned;
        ProposalId = null;
        ClosedById = memberId;
        ClosedAtUtc = now;
        CloseReason = reason;
        MustUpdateListing = true;
        if (Payment is { RefundableCents: > 0 and var paid })
            Refund(Id, paid, now);
    }

    /// <summary>Starts to give money back to the seeker. The sharer gets less, and the platform keeps less.</summary>
    /// <param name="id">Why: this exchange, because it was cancelled, or the claim that was decided.</param>
    /// <param name="cents">How much.</param>
    /// <param name="now">The time.</param>
    /// <returns>Whether that much was paid and isn't on its way back yet.</returns>
    public bool Refund(Guid id, int cents, DateTimeOffset now)
    {
        if (Payment is not { } payment || cents > payment.RefundableCents)
            return false;

        payment.GiveBack(cents);
        Refunds.Add(new SharingRefund { Id = id, ExchangeId = Id, Cents = cents, AskedAtUtc = now, NextStepAtUtc = now });
        return true;
    }
}

/// <summary>One message between the two members. It may carry terms.</summary>
internal sealed class ExchangeMessage
{
    public const int TextMaxLength = 2000;
    public const int InReturnMaxLength = 500;

    /// <summary>Chosen by the caller, so that sending the same message twice makes one.</summary>
    public required Guid Id { get; init; }

    public required Guid ExchangeId { get; init; }
    public required Guid AuthorId { get; init; }
    public required DateTimeOffset SentAtUtc { get; init; }

    /// <summary>What the member wrote. Empty when they only proposed terms.</summary>
    public required string Text { get; init; }

    /// <summary>What the seeker gives in return, in the member's words. Null when the message proposes nothing.</summary>
    public string? InReturn { get; init; }

    /// <summary>Optional euro cents, separate from anything offered in kind.</summary>
    public int? AmountCents { get; init; }

    /// <summary>What the platform keeps of <see cref="AmountCents" />, or null for nothing. Both members agree to it with the rest.</summary>
    public int? PlatformShareCents { get; init; }

    /// <summary>The day a lent item comes back. Null for produce, and when the message proposes nothing.</summary>
    public DateOnly? ReturnBy { get; init; }

    /// <summary>Whether its author deleted their account. The other member then no longer sees what it said.</summary>
    public bool IsDeleted { get; init; }

    /// <summary>Whether what it said is still stored although it is deleted, because a moderator may need it to decide about a report.</summary>
    public bool MustErase { get; init; }
}
