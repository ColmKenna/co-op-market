namespace CoopMarket.Web.Pages.Shared;

/// <summary>Model for <c>_DateRangeField.cshtml</c>, pairing an HTML date input with Irish calendar bounds and visible range instructions.</summary>
public sealed record DateRangeField(
    string Id,
    string Name,
    string Label,
    string ValidationKey,
    string? Value,
    string Min,
    string Max,
    string RangeHint,
    string? ContextHint = null,
    bool Required = true)
{
    public const string WithinOneYearHint = "Choose a date from today to a year from now.";

    public string HintId => $"{Id}-hint";
    public string ErrorId => $"{Id}-error";
    public string DescribedBy => $"{HintId} {ErrorId}";
    public string HintText => string.IsNullOrWhiteSpace(ContextHint) ? RangeHint : $"{ContextHint} {RangeHint}";

    /// <summary>Creates a date field constrained from Irish today through one year ahead, inclusive.</summary>
    public static DateRangeField WithinOneYear(
        string id,
        string name,
        string label,
        string validationKey,
        string? value,
        TimeProvider clock,
        string? contextHint = null,
        bool required = true) =>
        WithinOneYear(id, name, label, validationKey, value, IrishTime.Today(clock), contextHint, required);

    /// <summary>Creates a date field constrained from <paramref name="today" /> through one year ahead, inclusive.</summary>
    public static DateRangeField WithinOneYear(
        string id,
        string name,
        string label,
        string validationKey,
        string? value,
        DateOnly today,
        string? contextHint = null,
        bool required = true)
    {
        (DateOnly min, DateOnly max) = IrishTime.WithinOneYearRange(today);
        return new DateRangeField(
            id,
            name,
            label,
            validationKey,
            value,
            IrishTime.ToHtmlDate(min),
            IrishTime.ToHtmlDate(max),
            WithinOneYearHint,
            contextHint,
            required);
    }

    /// <summary>Creates a loan extension date field constrained after <paramref name="currentDueOn" /> (or today when overdue) through one year from today.</summary>
    public static DateRangeField LaterDueDate(
        string id,
        string name,
        string label,
        string validationKey,
        string? value,
        DateOnly today,
        DateOnly? currentDueOn,
        string? contextHint = null,
        bool required = true)
    {
        (DateOnly min, DateOnly max) = IrishTime.LaterDueDateRange(today, currentDueOn);
        string rangeHint = $"Choose a date from {IrishTime.Describe(min)} to {IrishTime.Describe(max)}.";
        return new DateRangeField(
            id,
            name,
            label,
            validationKey,
            value,
            IrishTime.ToHtmlDate(min),
            IrishTime.ToHtmlDate(max),
            rangeHint,
            contextHint,
            required);
    }
}
