using System.Globalization;

namespace CoopMarket.Services.Clients;

internal static class ClientGrantTypes
{
    public const string GrantTypeAuthorizationCode = "authorization_code";
    public const string GrantTypeClientCredentials = "client_credentials";
    public const string GrantTypeHybrid = "hybrid";
    public const string GrantTypeImplicit = "implicit";
    public const string GrantTypeDeviceCode = "urn:ietf:params:oauth:grant-type:device_code";

    public static string Prettify(string grantType)
    {
        string[] words = grantType.Replace('_', ' ').Split(' ', StringSplitOptions.RemoveEmptyEntries);
        return string.Join(" ", words.Select(w => CultureInfo.InvariantCulture.TextInfo.ToTitleCase(w)));
    }
}
