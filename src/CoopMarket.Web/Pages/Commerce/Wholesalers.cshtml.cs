using System.Net;
using CoopMarket.Web.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;

namespace CoopMarket.Web.Pages.Commerce;

[Authorize]
[NotWhileSuspended]
[RequireCommerceRole(CommerceRole.Salesperson)]
public sealed class WholesalersModel(CoopMarketApiClient apiClient) : PageModel
{
    [BindProperty(SupportsGet = true)] public string? Query { get; set; }
    [BindProperty(SupportsGet = true)] public int PageNumber { get; set; } = 1;

    public WholesalerSearchDto? SearchResults { get; private set; }
    public SalespersonAffiliationsDto? Affiliations { get; private set; }
    public Guid? FailedBusinessId { get; private set; }
    public string? FailedNote { get; private set; }
    public bool ApiFailed { get; private set; }

    public string? SummaryErrorMessage =>
        ModelState.TryGetValue(string.Empty, out var entry) && entry.Errors.Count > 0
            ? string.Join(" ", entry.Errors.Select(error => error.ErrorMessage))
            : null;

    public static string NoteErrorKey(Guid businessId) => $"note-{businessId}";

    public string? GetNoteError(Guid businessId) =>
        ModelState.TryGetValue(NoteErrorKey(businessId), out var entry) && entry.Errors.Count > 0
            ? string.Join(" ", entry.Errors.Select(error => error.ErrorMessage))
            : null;

    public async Task<IActionResult> OnGetAsync(CancellationToken cancellationToken)
    {
        if (await this.EnsureOwnProfileOrFailAsync(apiClient, failed => ApiFailed = failed, cancellationToken) is { } failure)
            return failure;

        await LoadPageAsync(cancellationToken);
        return Page();
    }

    public async Task<IActionResult> OnPostRequestAsync(
        Guid requestId, Guid businessId, string? note, string? query, int pageNumber, CancellationToken cancellationToken)
    {
        Guid id = requestId == Guid.Empty ? Guid.NewGuid() : requestId;
        ApiResult<Done> result = await apiClient.RequestAffiliationAsync(id, businessId, note, cancellationToken);

        return await this.FinishMutationAsync(
            result,
            new MutationRedirectOptions<Done>
            {
                SuccessMessage = "Affiliation request sent.",
                ReloadAsync = () => LoadPageAsync(cancellationToken),
                SetApiFailed = failed => ApiFailed = failed,
                RouteValues = new { query, pageNumber = PageNumberClamp.Clamp(pageNumber) },
                ConflictMessage = "You already have a waiting request or an active affiliation with this wholesaler.",
                NotFoundMessage = "That wholesaler is no longer available.",
                BeforeReload = () => RestoreSearchState(query, pageNumber),
                HandleValidationErrors = r => TryAddRequestValidationErrors(r, businessId, note)
            });
    }

    private bool TryAddRequestValidationErrors(ApiResult<Done> result, Guid businessId, string? note)
    {
        if (result.Status != HttpStatusCode.BadRequest || result.Errors is not { Count: > 0 })
            return false;

        bool hasNoteError = false;
        foreach ((string field, string[] messages) in result.Errors)
        {
            bool isNoteField = string.Equals(field, "note", StringComparison.OrdinalIgnoreCase);
            bool isBusinessIdField = string.Equals(field, "businessId", StringComparison.OrdinalIgnoreCase);

            string key = isNoteField
                ? businessId != Guid.Empty ? NoteErrorKey(businessId) : string.Empty
                : isBusinessIdField
                    ? string.Empty
                    : field;

            if (isNoteField)
                hasNoteError = true;

            foreach (string message in messages)
                ModelState.AddModelError(key, message);
        }

        if (hasNoteError && businessId != Guid.Empty)
        {
            FailedBusinessId = businessId;
            FailedNote = note;
        }

        return true;
    }

    public async Task<IActionResult> OnPostEndAsync(
        Guid affiliationId, string? query, int pageNumber, CancellationToken cancellationToken)
    {
        ApiResult<Done> result = await apiClient.EndAffiliationAsync(affiliationId, cancellationToken);

        return await this.FinishMutationAsync(
            result,
            new MutationRedirectOptions<Done>
            {
                SuccessMessage = "Affiliation ended.",
                ReloadAsync = () => LoadPageAsync(cancellationToken),
                SetApiFailed = failed => ApiFailed = failed,
                RouteValues = new { query, pageNumber = PageNumberClamp.Clamp(pageNumber) },
                ConflictMessage = "That affiliation has already changed.",
                NotFoundMessage = "That affiliation has already changed.",
                BeforeReload = () => RestoreSearchState(query, pageNumber)
            });
    }

    private void RestoreSearchState(string? query, int pageNumber)
    {
        Query = query;
        PageNumber = pageNumber;
        ModelState.Remove(nameof(Query));
        ModelState.Remove(nameof(PageNumber));
    }

    private async Task LoadPageAsync(CancellationToken cancellationToken)
    {
        PageNumber = PageNumberClamp.Clamp(PageNumber);
        ModelState.Remove(nameof(PageNumber));

        Task<ApiResult<WholesalerSearchDto>> searchTask = apiClient.SearchWholesalersAsync(Query, PageNumber, cancellationToken);
        Task<ApiResult<SalespersonAffiliationsDto>> affiliationsTask = apiClient.GetSalespersonAffiliationsAsync(cancellationToken);
        await Task.WhenAll(searchTask, affiliationsTask);

        ApiResult<WholesalerSearchDto> search = await searchTask;
        ApiResult<SalespersonAffiliationsDto> affiliations = await affiliationsTask;

        if (search.Status == HttpStatusCode.BadRequest)
            ModelState.AddErrors(search);
        else if (search.Value is null)
            ApiFailed = true;

        if (affiliations.Value is null)
            ApiFailed = true;

        SearchResults = search.Value;
        Affiliations = affiliations.Value;
    }
}
