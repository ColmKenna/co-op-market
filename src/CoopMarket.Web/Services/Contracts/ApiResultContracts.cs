using System.Net;

namespace CoopMarket.Web.Services;

/// <summary>An answer that carries nothing but its status.</summary>
public sealed record Done
{
    public static readonly Done Value = new();
}

/// <param name="Status"><see langword="null" /> when the API could not be reached.</param>
/// <param name="Value">The answer, or null when the request failed.</param>
/// <param name="Errors">What to correct, by field, when the status is 400.</param>
public sealed record ApiResult<T>(
    HttpStatusCode? Status, T? Value, IReadOnlyDictionary<string, string[]>? Errors = null) where T : class;
