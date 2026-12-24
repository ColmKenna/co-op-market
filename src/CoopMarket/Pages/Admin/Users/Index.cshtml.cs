using System.Security.Claims;
using CoopMarket.Configuration;
using CoopMarket.Services;
using CoopMarket.Services.Users;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.Extensions.Options;

namespace CoopMarket.Pages.Admin.Users;

public sealed class IndexModel : PageModel
{
    private readonly AdminConsoleOptions _options;
    private readonly IUserListService _userListService;

    public IndexModel(IUserListService userListService, IOptions<AdminConsoleOptions> options)
    {
        _userListService = userListService;
        _options = options.Value;
    }

    [BindProperty(SupportsGet = true)] public string? Filter { get; set; }

    [BindProperty(SupportsGet = true)] public int PageNumber { get; set; } = 1;

    public ListResult<UserListItem> Users { get; private set; } = default!;

    [TempData] public string? StatusMessage { get; set; }
    [TempData] public string? ErrorMessage { get; set; }
    [TempData] public string? WarningMessage { get; set; }

    private string? CurrentUserId =>
        HttpContext?.User.FindFirstValue(ClaimTypes.NameIdentifier) ?? HttpContext?.User.FindFirstValue("sub");

    private UserId? CurrentUser => CurrentUserId is { } id ? UserId.Create(id) : null;

    public async Task OnGetAsync(CancellationToken cancellationToken)
    {
        var pagination = Pagination.From(PageNumber, _options.DefaultPageSize);
        PageNumber = pagination.PageNumber;

        Users = await _userListService.GetUsersAsync(new ListQuery(Filter, pagination), cancellationToken);
    }

    public async Task<IActionResult> OnPostUnlockAsync(string id, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(id))
            return NotFound();

        UserUnlockResult result = await _userListService.UnlockUserAsync(
            new UserActionContext(UserId.Create(id), CurrentUser),
            cancellationToken);
        if (result.Status == UserUnlockStatus.NotFound)
            return NotFound();

        if (result.Status == UserUnlockStatus.SelfActionBlocked)
            ErrorMessage = result.Errors.Count > 0 ? string.Join(" ", result.Errors) : UserUnlockMessages.SelfActionBlocked;
        else if (result.Status == UserUnlockStatus.Failed)
            StatusMessage = UserUnlockMessages.FormatFailure(result);
        else
            StatusMessage = UserUnlockMessages.Success;

        return RedirectToPage(new { Filter, PageNumber });
    }
}