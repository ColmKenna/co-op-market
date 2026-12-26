using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc.RazorPages;

namespace CoopMarket.Web.Pages.Account;

/// <summary>What someone sees after they paused their account.</summary>
[AllowAnonymous]
public sealed class PausedModel : PageModel;
