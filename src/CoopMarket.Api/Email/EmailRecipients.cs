using System.Collections.Concurrent;
using System.Runtime.ExceptionServices;
using CoopMarket.Api.Modules.Members;

namespace CoopMarket.Api.Email;

/// <summary>Loads only the addresses needed by one batch. A failed lookup follows that item's normal retry path.</summary>
internal sealed class EmailRecipients
{
    private readonly ConcurrentDictionary<string, (string? Email, ExceptionDispatchInfo? Failure)> _recipients =
        new(StringComparer.Ordinal);

    public static async Task<EmailRecipients> LoadAsync(
        IAccountDetails accounts, IEnumerable<string> accountIds, CancellationToken token)
    {
        var recipients = new EmailRecipients();
        var options = new ParallelOptions { MaxDegreeOfParallelism = 8, CancellationToken = token };
        await Parallel.ForEachAsync(accountIds.Distinct(StringComparer.Ordinal), options, async (id, cancellationToken) =>
        {
            try
            {
                AccountDetails details = await accounts.GetAsync(id, cancellationToken);
                recipients._recipients[id] = (details.Email, null);
            }
            catch (Exception error) when (!cancellationToken.IsCancellationRequested)
            {
                recipients._recipients[id] = (null, ExceptionDispatchInfo.Capture(error));
            }
        });
        return recipients;
    }

    public string? EmailFor(string accountId)
    {
        var (email, failure) = _recipients[accountId];
        failure?.Throw();
        return email;
    }
}
