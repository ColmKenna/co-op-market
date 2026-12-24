using Duende.AccessTokenManagement;
using Microsoft.Extensions.Options;

namespace CoopMarket.Api.Modules.Members;

internal sealed class AccountDeletionOptions
{
    /// <summary>The client that the sign-in server lets delete accounts.</summary>
    public string ClientId { get; set; } = "coopmarket-api";

    public string ClientSecret { get; set; } = "";
}

/// <summary>What the API may do with accounts on the sign-in server.</summary>
internal interface ISignInAccounts
{
    /// <summary>Deletes an account for good. The sign-in server then confirms it by email. Safe to repeat.</summary>
    Task DeleteAsync(string accountId, CancellationToken cancellationToken);
}

/// <summary>Calls the sign-in server as the API itself, with credentials that allow nothing else.</summary>
internal sealed class SignInAccounts(HttpClient http) : ISignInAccounts
{
    private const string Scope = "accounts.delete";

    private static readonly ClientCredentialsClientName Client = ClientCredentialsClientName.Parse("sign-in-server");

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
        services.AddOptions<ClientCredentialsClient>(Client.ToString())
            .Configure<IOptions<AccountDeletionOptions>>((client, options) =>
            {
                client.TokenEndpoint = new Uri(address, "connect/token");
                client.ClientId = ClientId.Parse(options.Value.ClientId);
                client.ClientSecret = ClientSecret.Parse(options.Value.ClientSecret);
                client.Scope = Duende.AccessTokenManagement.Scope.Parse(Scope);
            });
        services.AddHttpClient<ISignInAccounts, SignInAccounts>(http => http.BaseAddress = address)
            .AddClientCredentialsTokenHandler(Client);
    }
}
