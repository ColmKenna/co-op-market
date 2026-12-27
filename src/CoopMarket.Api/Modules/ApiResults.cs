namespace CoopMarket.Api.Modules;

internal static class ApiResults
{
    public static IResult NoContentOrConflict(bool isDone) =>
        isDone ? Results.NoContent() : Results.Conflict();
}
