namespace CoopMarket.Services.Users;

/// <summary>
///     Retrieves and manages ASP.NET Core Identity users for display on the Admin console.
/// </summary>
public interface IUserListService
{
    /// <summary>
    ///     Returns a filtered, paged list of users ordered by username.
    /// </summary>
    /// <param name="filter">
    ///     Optional case-insensitive substring matched against username, email, or full name.
    ///     A null or whitespace-only value returns all users.
    /// </param>
    /// <param name="pagination">Pagination settings (page number and page size).</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    Task<ListResult<UserListItem>> GetUsersAsync(
        ListQuery query,
        CancellationToken cancellationToken = default);

    /// <summary>
    ///     Unlocks a locked-out user account by clearing their lockout end date and resetting access failed count.
    ///     Blocked when the target is the current administrator.
    /// </summary>
    /// <param name="context">The target user and acting administrator context.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>A result that distinguishes a missing user, a blocked self-action, and an Identity operation failure.</returns>
    Task<UserUnlockResult> UnlockUserAsync(
        UserActionContext context,
        CancellationToken cancellationToken = default);
}