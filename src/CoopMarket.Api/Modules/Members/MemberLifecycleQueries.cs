using CoopMarket.Api.Modules.Members.Data;

namespace CoopMarket.Api.Modules.Members;

/// <summary>Shared query predicates for departure and suspension lifecycle states.</summary>
internal static class MemberLifecycleQueries
{
    public static IQueryable<Departure> ActivePauses(this IQueryable<Departure> departures) =>
        departures.Where(departure =>
            departure.ConfirmedAtUtc != null &&
            departure.FinishedAtUtc == null &&
            departure.DeleteAtUtc != null);

    public static IQueryable<Departure> Unconfirmed(this IQueryable<Departure> departures) =>
        departures.Where(departure =>
            departure.FinishedAtUtc == null &&
            departure.ConfirmedAtUtc == null);

    public static IQueryable<Departure> OpenPauses(this IQueryable<Departure> departures) =>
        departures.Where(departure =>
            departure.FinishedAtUtc == null &&
            departure.DeleteAtUtc != null);

    public static IQueryable<Suspension> Running(this IQueryable<Suspension> suspensions) =>
        suspensions.Where(suspension => suspension.EndedAtUtc == null);
}
