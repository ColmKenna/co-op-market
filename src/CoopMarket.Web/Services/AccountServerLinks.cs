namespace CoopMarket.Web.Services;

/// <summary>Builds links from the website to the sign-in server's account management page.</summary>
internal static class AccountServerLinks
{
    private const string DefaultAuthority = "https://localhost:7201";
    private const string DefaultClientId = "coopmarket-web";

    public static string ManageAccountUrl(IConfiguration configuration, string returnPage)
    {
        string authority = configuration["Auth:Authority"] ?? DefaultAuthority;
        string clientId = configuration["Auth:ClientId"] ?? DefaultClientId;
        return $"{authority.TrimEnd('/')}/Account/Manage"
               + $"?client={Uri.EscapeDataString(clientId)}"
               + $"&returnPage={Uri.EscapeDataString(returnPage)}";
    }
}
