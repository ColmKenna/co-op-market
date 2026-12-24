using CoopMarket.Services.AuditLogs;

namespace CoopMarket.Services.Users;

public sealed class UserListService(
    IIdentityUserAdministrationStore store,
    IAuditWriter auditWriter) : IUserListService
{
    private readonly CategoryAuditHelper _audit = new(auditWriter, AuditCategory.User);
    private readonly IIdentityUserAdministrationStore _store = store;

    public Task<ListResult<UserListItem>> GetUsersAsync(
        ListQuery query,
        CancellationToken cancellationToken = default) =>
        _store.GetUsersAsync(query, cancellationToken);

    public Task<UserUnlockResult> UnlockUserAsync(
        UserActionContext context,
        CancellationToken cancellationToken = default) =>
        UserUnlockWorkflow.UnlockAsync(_store, _audit, context, cancellationToken);
}