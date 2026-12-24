using System.Net;
using CoopMarket.Web.Services;
using Microsoft.AspNetCore.Mvc.ModelBinding;

namespace CoopMarket.Web.Pages;

internal static class ApiErrors
{
    /// <summary>Shows what the API says needs correcting next to the fields, which have the same names.</summary>
    /// <returns>Whether there was anything to correct.</returns>
    public static bool AddErrors<T>(this ModelStateDictionary modelState, ApiResult<T> result) where T : class
    {
        if (result.Status != HttpStatusCode.BadRequest || result.Errors is null)
            return false;

        foreach ((string field, string[] messages) in result.Errors)
            foreach (string message in messages)
                modelState.AddModelError(field, message);
        return true;
    }
}
