using System.Text.Json.Serialization;

namespace CoopMarket.Api.Modules.Ordering.Data;

/// <summary>Stored by number, so never reuse a value.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<PaymentMethod>))]
internal enum PaymentMethod
{
    BankTransfer = 0,
    Card = 1,
    Cash = 2,
    Cheque = 3,
    Other = 4
}

/// <summary>Money that the seller says they received. It is never deleted: undoing one leaves it here with the reason.</summary>
internal sealed class Payment
{
    public const int ReferenceLimit = 60;
    public const int NotesLimit = 500;
    public const int ReasonLimit = 500;

    /// <summary>Chosen by the page, so that sending the form twice records it once.</summary>
    public Guid Id { get; init; }

    public Guid OrderId { get; init; }
    public decimal Amount { get; init; }
    public DateOnly PaidOn { get; init; }
    public PaymentMethod Method { get; init; }
    public string? Reference { get; init; }

    /// <summary>Only for the seller.</summary>
    public string? Notes { get; init; }

    public DateTimeOffset RecordedAtUtc { get; init; }
    public DateTimeOffset? UndoneAtUtc { get; set; }
    public string? UndoReason { get; set; }
}

/// <summary>Takes back some or all of an invoice.</summary>
internal sealed class CreditNote
{
    public const int ReasonLimit = 500;

    /// <summary>For a cancelled order, the reason also names the order.</summary>
    public const int StoredReasonLimit = ReasonLimit + 100;

    /// <summary>Chosen by the page, so that sending the form twice makes one. For a cancelled order it is the API's choice.</summary>
    public Guid Id { get; init; }

    public Guid OrderId { get; init; }
    public Guid BusinessId { get; init; }

    /// <summary>Counts from 1 for each seller, without gaps, apart from the invoices.</summary>
    public int Number { get; init; }

    public DateOnly IssuedOn { get; init; }

    /// <summary>With VAT.</summary>
    public decimal Total { get; init; }

    public required string Reason { get; init; }

    /// <summary>One for each VAT rate it touches. None when the seller isn't registered for VAT.</summary>
    public List<CreditNoteVat> Vats { get; init; } = [];
}

internal sealed class CreditNoteVat
{
    public Guid OrderId { get; init; }
    public Guid CreditNoteId { get; init; }
    public decimal Rate { get; init; }
    public decimal Net { get; init; }
    public decimal Amount { get; init; }
}

/// <summary>Stored by number, so never reuse a value.</summary>
internal enum DocumentKind
{
    Invoice = 0,

    /// <summary>Confirms that an invoice is paid in full.</summary>
    Receipt = 1,

    CreditNote = 2,

    /// <summary>Confirms that the buyer changed their mind. It has nothing attached.</summary>
    Withdrawal = 3
}

/// <summary>A document that still has to be emailed to the buyer.</summary>
internal sealed class DocumentEmail
{
    public Guid Id { get; init; }
    public Guid OrderId { get; init; }
    public DocumentKind Kind { get; init; }

    /// <summary>Only for a credit note.</summary>
    public Guid? CreditNoteId { get; init; }

    /// <summary>Only for a withdrawal.</summary>
    public Guid? WithdrawalId { get; init; }

    public DateTimeOffset DueAtUtc { get; init; }
    public int Attempts { get; init; }
}
