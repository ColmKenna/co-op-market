using CoopMarket.Web.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;

namespace CoopMarket.Web.Pages.Projects;

/// <summary>Shows community projects around a place. The whole search is in the address, so it survives signing in.</summary>
[AllowAnonymous]
public sealed class IndexModel(CoopMarketApiClient apiClient) : PageModel
{
    private const int DefaultRadius = 25;

    public static readonly IReadOnlyList<int> Radii = [10, DefaultRadius, 50, 100, 500];

    [BindProperty(SupportsGet = true)] public string? Place { get; set; }
    [BindProperty(SupportsGet = true)] public int Radius { get; set; } = DefaultRadius;
    [BindProperty(SupportsGet = true)] public bool OpenOnly { get; set; }
    [BindProperty(SupportsGet = true)] public int PageNumber { get; set; } = 1;

    public IReadOnlyList<string> Places { get; private set; } = [];
    public NearbyProjectsDto? Found { get; private set; }
    public IReadOnlyList<MemberCommitmentDto> Commitments { get; private set; } = [];
    public bool ApiFailed { get; private set; }

    public int WiderRadius => Radii.FirstOrDefault(radius => radius > Radius);

    public static string Describe(int radius) => radius == Radii[^1] ? "Anywhere" : $"Within {radius} km";

    public async Task<IActionResult> OnGetAsync(CancellationToken cancellationToken)
    {
        if (!Radii.Contains(Radius))
            Radius = DefaultRadius;
        PageNumber = Math.Max(PageNumber, 1);

        bool asked = Request.Query.ContainsKey(nameof(Place));
        Task<ApiResult<MemberCommitmentDto[]>>? commitmentsTask = User.HasDisplayName()
            ? apiClient.GetMyCommitmentsAsync(cancellationToken)
            : null;
        if (!asked && User.TryGetDisplayName(out string displayName))
            Place = (await apiClient.EnsureOwnProfileAsync(displayName, cancellationToken)).Value?.Area;

        Task<ApiResult<string[]>> placesTask = apiClient.GetPlacesAsync(cancellationToken);
        if (asked || Place is not null)
        {
            ApiResult<NearbyProjectsDto> result =
                await apiClient.GetNearbyProjectsAsync(Place ?? "", Radius, OpenOnly, PageNumber, cancellationToken);
            Found = result.Value;
            Place = Found?.Place ?? Place;
            if (Found is { Projects.Count: 0 } && PageNumber > 1)
                return RedirectToPage(new { Place, Radius, OpenOnly, PageNumber = 1 });

            ApiFailed = Found is null && !ModelState.AddErrors(result);
        }

        string[]? places = (await placesTask).Value;
        ApiFailed |= places is null;
        Places = places ?? [];
        if (commitmentsTask is not null)
            Commitments = (await commitmentsTask).Value ?? [];
        return Page();
    }
}
