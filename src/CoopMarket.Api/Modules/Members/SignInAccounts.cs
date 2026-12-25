using Duende.AccessTokenManagement;
using Microsoft.Extensions.Options;

namespace CoopMarket.Api.Modules.Members;

internal sealed class AccountDeletionOptions
{
    /// <summary>The client that the sign-in server lets delete accounts, and read them for a member's copy of their data.</summary>
    public string ClientId { get; set; } = "coopmarket-api";

    public string ClientSecret { get; set; } = "";
}

/// <summary>What the API may do with accounts on the sign-in server.</summary>
internal interface ISignInAccounts
{
    /// <summary>Deletes an account for good. The sign-in server then confirms it by email. Safe to repeat.</summary>
    Task DeleteAsync(string accountId, CancellationToken cancellationToken);
}

/// <summary>What the sign-in server knows about a person.</summary>
/// <param name="Consents">What they agreed to or stated when they registered.</param>
internal sealed record AccountDetails(
    string? FullName, string? Email, string? PhoneNumber, bool UsesSecondFactor, IReadOnlyList<AccountConsent> Consents);

/// <param name="Kind">What it is, such as <c>PrivacyNotice</c>.</param>
/// <param name="NoticeVersion">The version of the notice, or null for a statement.</param>
/// <param name="GivenAtUtc">When they agreed to it.</param>
internal sealed record AccountConsent(string Kind, string? NoticeVersion, DateTimeOffset GivenAtUtc);

/// <summary>Reads an account on the sign-in server. Only for the copy of their data that a member asks for.</summary>
internal interface IAccountDetails
{
    Task<AccountDetails> GetAsync(string accountId, CancellationToken cancellationToken);
}

/// <summary>Calls the sign-in server as the API itself, with a token that allows reading and nothing else.</summary>
internal sealed class AccountDetailsReader(HttpClient http) : IAccountDetails
{
    public async Task<AccountDetails> GetAsync(string accountId, CancellationToken cancellationToken) =>
        await http.GetFromJsonAsync<AccountDetails>($"api/accounts/{Uri.EscapeDataString(accountId)}", cancellationToken) ??
        throw new InvalidOperationException("The sign-in server sent no account details.");
}

/// <summary>Calls the sign-in server as the API itself, with a token that allows deleting and nothing else.</summary>
internal sealed class SignInAccounts(HttpClient http) : ISignInAccounts
{
    public async Task DeleteAsync(string accountId, CancellationToken cancellationToken)
    {
        using HttpResponseMessage response =
            await http.DeleteAsync($"api/accounts/{Uri.EscapeDataString(accountId)}", cancellationToken);
        response.EnsureSuccessStatusCode();
    }

    /// <param name="services">Where to add it.</param>
    /// <param name="authority">The sign-in server's address.</param>
    public static void Add(IServiceCollection services, string authority)
    {
        var address = new Uri(authority.TrimEnd('/') + "/");
        services.AddOptions<AccountDeletionOptions>().BindConfiguration("AccountDeletion")
            .Validate(
                options => options is { ClientId.Length: > 0, ClientSecret.Length: > 0 },
                "AccountDeletion:ClientSecret must be the secret of the client that may delete accounts on the sign-in server.")
            .ValidateOnStart();
        services.AddClientCredentialsTokenManagement();
        services.AddHttpClient<ISignInAccounts, SignInAccounts>(http => http.BaseAddress = address)
            .AddClientCredentialsTokenHandler(AddClient(services, address, "accounts.delete"));
        services.AddHttpClient<IAccountDetails, AccountDetailsReader>(http => http.BaseAddress = address)
            .AddClientCredentialsTokenHandler(AddClient(services, address, "accounts.read"));
    }

    /// <summary>Each call gets a token for its own scope only.</summary>
    private static ClientCredentialsClientName AddClient(IServiceCollection services, Uri address, string scope)
    {
        services.AddOptions<ClientCredentialsClient>(scope)
            .Configure<IOptions<AccountDeletionOptions>>((client, options) =>
            {
                client.TokenEndpoint = new Uri(address, "connect/token");
                client.ClientId = ClientId.Parse(options.Value.ClientId);
                client.ClientSecret = ClientSecret.Parse(options.Value.ClientSecret);
                client.Scope = Duende.AccessTokenManagement.Scope.Parse(scope);
            });
        return ClientCredentialsClientName.Parse(scope);
    }
}
