using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
using System.Text.Json.Serialization;
using Polly;

namespace CoopMarket.Web.Services;

/// <param name="DistanceKm">Roughly how far away they are, or null when that isn't known.</param>
/// <param name="IsSuspended">Whether an administrator suspended them. Only they and the staff still see the profile.</param>
/// <param name="CanSuspend">Whether the member who asks may suspend or reinstate them.</param>
public sealed record MemberDto(Guid Id, string DisplayName, DateTimeOffset JoinedAtUtc, string? Area, bool IsYou,
    int? DistanceKm = null, VerificationSummaryDto? Verification = null, bool IsVerificationPending = false,
    bool IsSuspended = false, bool CanSuspend = false);

/// <summary>Why the member can't take part at the moment.</summary>
/// <param name="ContactEmail">Where they can object.</param>
public sealed record SuspensionNoticeDto(string Reason, DateTimeOffset StartedAtUtc, string ContactEmail);

/// <param name="Current">Null when the member isn't suspended.</param>
public sealed record OwnSuspensionDto(SuspensionNoticeDto? Current);

public sealed record RunningSuspensionDto(Guid MemberId, string MemberName, DateTimeOffset StartedAtUtc);

public sealed record RunningSuspensionsDto(IReadOnlyList<RunningSuspensionDto> Running, bool HasMore);

/// <param name="Reason">What the member reads.</param>
/// <param name="PrivateNote">What only administrators read, or null.</param>
/// <param name="CaseId">The report that led to it, or null.</param>
/// <param name="StartedBy">The administrator's account.</param>
/// <param name="EndedBy">Who reinstated the member, or null when it still runs or they left.</param>
/// <param name="EndedAtUtc">Null while it runs.</param>
public sealed record SuspensionDto(
    Guid Id, string Reason, string? PrivateNote, Guid? CaseId, string StartedBy, DateTimeOffset StartedAtUtc,
    string? EndedBy, DateTimeOffset? EndedAtUtc);

/// <param name="MemberName">Whose record it is, or null when they left.</param>
/// <param name="IsYou">Whether it is the administrator's own record, which they can't change.</param>
/// <param name="Suspensions">Latest first.</param>
public sealed record SuspensionHistoryDto(string? MemberName, bool IsYou, IReadOnlyList<SuspensionDto> Suspensions)
{
    public SuspensionDto? Running => Suspensions.FirstOrDefault(suspension => suspension.EndedAtUtc is null);
}

/// <summary>What an administrator checked about a member.</summary>
/// <param name="IdentityAtUtc">When their identity was approved, or null.</param>
/// <param name="AddressAtUtc">When their address was approved, or null.</param>
/// <param name="HasMoved">Whether they chose another town after the address was checked.</param>
public sealed record VerificationSummaryDto(DateTimeOffset? IdentityAtUtc, DateTimeOffset? AddressAtUtc, bool HasMoved);

[JsonConverter(typeof(JsonStringEnumConverter<VerificationKind>))]
public enum VerificationKind
{
    Identity,
    Address
}

/// <summary>How evidence that a member sent stands.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<VerificationStatus>))]
public enum VerificationStatus
{
    Pending,
    Approved,
    Rejected,
    Withdrawn,
    Expired
}

/// <param name="Reason">Why it was rejected, or null.</param>
/// <param name="HasMoved">Whether the member chose another town since, for an address.</param>
public sealed record OwnSubmissionDto(
    Guid Id, VerificationKind Kind, VerificationStatus Status, DateTimeOffset SentAtUtc, string? Reason, bool HasMoved);

/// <param name="Summary">What other members see, or null when nothing was checked.</param>
/// <param name="Latest">What the member sent last, unless they took it back, or null.</param>
public sealed record OwnVerificationDto(VerificationSummaryDto? Summary, string? Area, OwnSubmissionDto? Latest);

/// <param name="IsNewAddress">Whether an address of theirs was approved before.</param>
/// <param name="IsLate">Whether it has waited too long.</param>
public sealed record WaitingVerificationDto(
    Guid Id, string MemberName, VerificationKind Kind, string? Place, bool IsNewAddress, DateTimeOffset SentAtUtc, bool IsLate);

public sealed record VerificationQueueDto(IReadOnlyList<WaitingVerificationDto> Waiting, bool HasMore);

/// <param name="FullName">The name on their account, or null once it is decided.</param>
/// <param name="Place">The town they had chosen when they sent it, or null.</param>
/// <param name="PictureIds">None once it is decided.</param>
public sealed record VerificationDto(
    Guid Id, Guid MemberId, string? MemberName, string? FullName, VerificationKind Kind, string? Place, bool HasMoved,
    bool IsNewAddress, DateTimeOffset SentAtUtc, VerificationStatus Status, DateTimeOffset? DecidedAtUtc, string? Reason,
    IReadOnlyList<Guid> PictureIds);

/// <summary>How a member was reviewed.</summary>
/// <param name="Average">Out of 5, to one decimal.</param>
public sealed record ReviewSummaryDto(int Count, double Average);

/// <param name="Rating">From 1 to 5.</param>
/// <param name="AuthorName">Who wrote it, or null when they left.</param>
public sealed record ReviewDto(
    int Rating, string Comment, string? AuthorName, DateTimeOffset CreatedAtUtc, DateTimeOffset? EditedAtUtc);

/// <param name="Summary">Of every review, or null when there are none.</param>
/// <param name="Reviews">One page, newest first.</param>
public sealed record ReviewsDto(ReviewSummaryDto? Summary, IReadOnlyList<ReviewDto> Reviews, bool HasMore);

/// <param name="Show">Whether to ask the member for their location. The API says yes only once.</param>
public sealed record AreaPromptDto(bool Show);

/// <summary>What a listing offers: something to lend, or food to give away.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<ListingKind>))]
public enum ListingKind
{
    Item,
    Produce
}

/// <param name="HasExpired">Whether it is produce past its date, which people can no longer find.</param>
/// <param name="IsOnLoan">Whether someone has it. It isn't available then.</param>
public sealed record ListingSummaryDto(
    Guid Id, ListingKind Kind, string Title, string Area, bool IsAvailable, bool HasExpired, Guid PhotoId,
    bool IsOnLoan = false);

/// <summary>What a member typed about a listing.</summary>
public sealed record ListingInput(
    string? Title, string? Description, string? Quantity, string? UseBy, string? Place, IReadOnlyList<IFormFile> Photos,
    IReadOnlyList<Guid> KeepPhotos);

public sealed record NearbyListingDto(
    Guid Id, ListingKind Kind, string Title, string? Quantity, DateOnly? UseBy, string Area, int DistanceKm, Guid PhotoId,
    string MemberName, bool IsOnLoan = false, ReviewSummaryDto? Reviews = null, VerificationSummaryDto? Verification = null);

/// <param name="Place">The place's full name, however it was typed.</param>
/// <param name="Listings">One page, nearest first.</param>
/// <param name="HasMore">Whether another page follows.</param>
public sealed record NearbyDto(string Place, IReadOnlyList<NearbyListingDto> Listings, bool HasMore);

public sealed record ListingDto(
    Guid Id, ListingKind Kind, string Title, string Description, string? Quantity, DateOnly? UseBy, string Area,
    bool IsAvailable, bool HasExpired, DateTimeOffset PublishedAtUtc, IReadOnlyList<Guid> PhotoIds, Guid MemberId, string MemberName, bool IsYours,
    int? DistanceKm = null, bool IsPromised = false, bool IsOnLoan = false,
    ReviewSummaryDto? Reviews = null, VerificationSummaryDto? Verification = null);

/// <summary>How a request stands.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<RequestStatus>))]
public enum RequestStatus
{
    Open,
    Accepted,
    Declined,
    Expired,
    ListingRemoved,
    ListingClosed,
    MemberUnavailable
}

/// <param name="IsYours">Whether the member made the request. Otherwise they received it.</param>
/// <param name="MemberName">The other member, or null when they left.</param>
public sealed record RequestSummaryDto(
    Guid Id, Guid ListingId, string ListingTitle, RequestStatus Status, bool IsYours, string? MemberName,
    ExchangeStatus? ExchangeStatus = null, DateOnly? DueOn = null, bool IsOverdue = false);

/// <summary>Something the member has borrowed.</summary>
/// <param name="Id">The request that led to it.</param>
/// <param name="MemberName">Who lent it, or null when they left.</param>
/// <param name="DueOn">The last day of the loan.</param>
public sealed record LoanDto(Guid Id, string ListingTitle, string? MemberName, DateOnly DueOn, bool IsOverdue);

/// <summary>How an exchange stands, once the owner said yes.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<ExchangeStatus>))]
public enum ExchangeStatus
{
    Arranging,
    Agreed,
    Abandoned,
    Cancelled,
    OnLoan,
    Completed
}

/// <param name="Id">The proposal, to accept it by.</param>
/// <param name="IsYours">Whether the member proposed them.</param>
/// <param name="ReturnBy">The day a lent item comes back, or null for produce.</param>
public sealed record TermsDto(Guid Id, bool IsYours, string InReturn, DateOnly? ReturnBy);

/// <param name="Text">Empty when the message only proposes terms.</param>
/// <param name="InReturn">Part of the terms it proposes, or null when it proposes none.</param>
/// <param name="IsDeleted">Whether its author left, so that what it said is gone.</param>
public sealed record MessageDto(
    Guid Id, bool IsYours, string Text, string? InReturn, DateOnly? ReturnBy, DateTimeOffset SentAtUtc, bool IsDeleted = false);

/// <param name="Agreed">The terms that apply, or null.</param>
/// <param name="Proposed">Terms that wait for an answer, or null.</param>
/// <param name="ClosedByYou">Whether the member ended it, or null when it is open or the site ended it.</param>
/// <param name="Messages">Oldest first.</param>
/// <param name="YouConfirmed">Whether the member said that it changed hands.</param>
/// <param name="OtherConfirmed">Whether the other member said so.</param>
/// <param name="CanConfirm">Whether they can say so. They can't once the agreed return date has passed.</param>
/// <param name="DueOn">The last day of the loan, once it changed hands.</param>
/// <param name="ReturnedAtUtc">When the owner confirmed that the item is back.</param>
/// <param name="YourReview">What the member wrote about the other one.</param>
/// <param name="TheirReview">What the other one wrote about the member.</param>
/// <param name="WasMemberUnavailable">Whether it ended because one of the members was suspended.</param>
/// <param name="IsOtherSuspended">Whether the other member of a running loan is suspended now.</param>
public sealed record ExchangeDto(
    ExchangeStatus Status, TermsDto? Agreed, DateTimeOffset? AgreedAtUtc, TermsDto? Proposed, bool? ClosedByYou,
    DateTimeOffset? ClosedAtUtc, string? CloseReason, IReadOnlyList<MessageDto> Messages,
    bool YouConfirmed = false, bool OtherConfirmed = false, bool CanConfirm = false, DateOnly? DueOn = null, bool IsOverdue = false,
    DateTimeOffset? ReturnedAtUtc = null, ReviewDto? YourReview = null, ReviewDto? TheirReview = null,
    bool WasMemberUnavailable = false, bool IsOtherSuspended = false)
{
    /// <summary>Whether the members can still agree other terms, or end it.</summary>
    public bool IsBeforeHandover => Status is ExchangeStatus.Arranging or ExchangeStatus.Agreed;

    /// <summary>Whether the members can still write to each other.</summary>
    public bool IsOpen => IsBeforeHandover || Status == ExchangeStatus.OnLoan;
}

/// <param name="CanExtend">Whether it is about to expire, so that the member who made it may keep it open.</param>
/// <param name="MemberId">The other member, or null when their profile can't be seen.</param>
/// <param name="MemberName">The other member's name, or null when they left.</param>
public sealed record RequestDto(
    Guid Id, Guid ListingId, ListingKind ListingKind, string ListingTitle, string Purpose, string Timing, RequestStatus Status,
    DateTimeOffset CreatedAtUtc, DateTimeOffset ExpiresAtUtc, bool IsYours, bool CanExtend, Guid? MemberId, string? MemberName,
    int? DistanceKm, ReviewSummaryDto? Reviews = null, VerificationSummaryDto? Verification = null);

/// <summary>What an alert is about.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<AlertKind>))]
public enum AlertKind
{
    RequestReceived,
    RequestAccepted,
    RequestDeclined,
    RequestExpiring,
    RequestExpired,
    ListingChanged,
    ListingRemoved,
    MessageReceived,
    TermsProposed,
    TermsAgreed,
    ExchangeAbandoned,
    ExchangeCancelled,
    HandoverConfirmed,
    LoanStarted,
    ProduceCollected,
    LoanDueSoon,
    BorrowedOverdue,
    LentOverdue,
    ListingClosed,
    ItemReturned,
    LoanExtended,
    ReviewReceived,
    ListingTakenDown,
    ReportUpheld,
    ReportDismissed,
    OwnListingTakenDown,
    WarningReceived,
    VerificationApproved,
    VerificationRejected,
    VerificationExpired,
    MemberSuspended,
    MemberUnavailable,
    AccountSuspended,
    AccountReinstated
}

/// <param name="SubjectId">The listing when it changed, the case for a report or a warning, the member's profile for a verification,
/// and otherwise the request.</param>
/// <param name="ActorName">Who did it, or null when nobody did or they left.</param>
public sealed record AlertDto(
    Guid Id, AlertKind Kind, Guid SubjectId, string Title, string? ActorName, DateTimeOffset CreatedAtUtc, bool IsSeen);

/// <param name="Urgent">Every alert that still needs something done, whatever the page.</param>
public sealed record AlertsDto(IReadOnlyList<AlertDto> Urgent, IReadOnlyList<AlertDto> Alerts, bool HasMore);

public sealed record UnseenDto(int Count);

/// <summary>What a report is about.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<ReportSubject>))]
public enum ReportSubject
{
    Listing,
    Member,
    Conversation
}

/// <summary>Why a member reports something.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<ReportReason>))]
public enum ReportReason
{
    Unsafe,
    Dishonest,
    Inappropriate,
    Other
}

/// <summary>What a member may know about something they reported, or that was reported about them.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<ReportProgress>))]
public enum ReportProgress
{
    Waiting,
    Dismissed,
    Upheld,
    ListingRemoved,
    Warned
}

public sealed record ReportReceivedDto(Guid CaseId);

public sealed record OwnReportDto(ReportReason Reason, string Details, DateTimeOffset ReportedAtUtc);

/// <param name="Title">The listing's title, or empty for a member.</param>
/// <param name="MemberName">Who it is about, or null when that is the member who asks or they left.</param>
/// <param name="IsAboutYou">Whether it is about the member who asks. Otherwise they reported it.</param>
/// <param name="Note">What a moderator wrote to the member it is about, or null.</param>
public sealed record OwnCaseDto(
    ReportSubject SubjectType, string Title, string? MemberName, bool IsAboutYou, IReadOnlyList<OwnReportDto> Reports,
    ReportProgress Progress, string? Note, DateTimeOffset? ClosedAtUtc);

[JsonConverter(typeof(JsonStringEnumConverter<Severity>))]
public enum Severity
{
    Low,
    Normal,
    High,
    Urgent
}

/// <summary>What a moderator decided.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<CaseOutcome>))]
public enum CaseOutcome
{
    Dismissed,
    ListingRemoved,
    Warned,
    Escalated
}

/// <summary>What an administrator decided about a report that a moderator passed on.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<ReviewOutcome>))]
public enum ReviewOutcome
{
    NotSuspended,
    Suspended
}

/// <param name="ReporterName">Who reported it, or null when they left.</param>
public sealed record CaseReportDto(string? ReporterName, ReportReason Reason, string Details, DateTimeOffset ReportedAtUtc);

/// <param name="Title">The listing's title at the time, or empty for a member.</param>
/// <param name="MemberName">Who it is about, or null when they left.</param>
/// <param name="Outcome">Null while it is open.</param>
public sealed record CaseSummaryDto(
    Guid Id, ReportSubject SubjectType, Guid SubjectId, string Title, Guid MemberId, string? MemberName, Severity Severity,
    DateTimeOffset OpenedAtUtc, CaseOutcome? Outcome, DateTimeOffset? ClosedAtUtc, IReadOnlyList<CaseReportDto> Reports);

public sealed record QueueDto(IReadOnlyList<CaseSummaryDto> Cases, bool HasMore);

[JsonConverter(typeof(JsonStringEnumConverter<CaseEventKind>))]
public enum CaseEventKind
{
    Ranked,
    ConversationRead,
    Closed,
    Reviewed
}

public sealed record CaseEventDto(CaseEventKind Kind, string? Detail, string AccountId, DateTimeOffset AtUtc);

/// <param name="Description">The listing's description at the first report, or null.</param>
/// <param name="Review">What an administrator decided once a moderator passed it on, or null.</param>
/// <param name="ReviewNote">Why they didn't suspend the member, or null.</param>
/// <param name="EarlierCases">How often a moderator already acted on reports about this member.</param>
public sealed record CaseDto(
    CaseSummaryDto Case, string? Description, string? Note, int EarlierCases, IReadOnlyList<CaseEventDto> Events,
    ReviewOutcome? Review = null, string? ReviewNote = null);

/// <summary>A message in a conversation that a moderator opened.</summary>
/// <param name="AuthorName">Who wrote it, or null when they left.</param>
/// <param name="IsDeleted">Whether the text is gone, because its author left.</param>
public sealed record ReadMessageDto(
    string? AuthorName, string Text, string? InReturn, DateOnly? ReturnBy, DateTimeOffset SentAtUtc, bool IsDeleted = false);

public sealed record AccountDto(IReadOnlyList<string> Roles)
{
    public bool IsAdministrator => Roles.Contains("SysAdmin");
    public bool CanModerate => IsAdministrator || Roles.Contains("Moderator");
}

/// <summary>An answer that carries nothing but its status.</summary>
public sealed record Done
{
    public static readonly Done Value = new();
}

/// <param name="Status"><see langword="null" /> when the API could not be reached.</param>
/// <param name="Value">The answer, or null when the request failed.</param>
/// <param name="Errors">What to correct, by field, when the status is 400.</param>
public sealed record ApiResult<T>(
    HttpStatusCode? Status, T? Value, IReadOnlyDictionary<string, string[]>? Errors = null) where T : class;

/// <summary>A streamed photo response from the API. Dispose after streaming completes.</summary>
public sealed class PhotoResponse : IDisposable
{
    private readonly HttpResponseMessage? _response;

    public PhotoResponse(HttpStatusCode? status, HttpResponseMessage? response = null, Stream? content = null)
    {
        Status = status;
        _response = response;
        Content = content;
    }

    public HttpStatusCode? Status { get; }
    public Stream? Content { get; }
    public string? ContentType => _response?.Content.Headers.ContentType?.ToString();
    public string? ETag => _response?.Headers.ETag?.ToString();
    public string? CacheControl => _response?.Headers.CacheControl?.ToString();

    public void Dispose()
    {
        Content?.Dispose();
        _response?.Dispose();
    }
}

/// <summary>Calls <c>CoopMarket.Api</c> as the signed-in user, or as nobody for a visitor.</summary>
public sealed class CoopMarketApiClient(HttpClient httpClient)
{
    /// <summary>Creates the signed-in member's profile the first time, and returns it unchanged after that.</summary>
    public Task<ApiResult<MemberDto>> EnsureOwnProfileAsync(string displayName, CancellationToken cancellationToken) =>
        SendAsync<MemberDto>(
            token => httpClient.PutAsJsonAsync("/api/v1/members/me", new { displayName }, token), cancellationToken);

    /// <summary>
    ///     Starts deleting the signed-in member's account for good. The answer is 401 when they signed in too long ago, 409
    ///     when something isn't finished with another member, and 403 for the staff. Safe to repeat.
    /// </summary>
    public Task<ApiResult<Done>> DeleteAccountAsync(CancellationToken cancellationToken) =>
        SendAsync(token => httpClient.DeleteAsync("/api/v1/members/me", token), Nothing, cancellationToken);

    public Task<ApiResult<MemberDto>> GetMemberAsync(Guid id, CancellationToken cancellationToken) =>
        SendAsync<MemberDto>(token => httpClient.GetAsync($"/api/v1/members/{id}", token), cancellationToken);

    public Task<ApiResult<MemberDto>> SetAreaAsync(string? place, CancellationToken cancellationToken) =>
        SendAsync<MemberDto>(
            token => httpClient.PutAsJsonAsync("/api/v1/members/me/area", new { place }, token), cancellationToken);

    public Task<ApiResult<AreaPromptDto>> TakeAreaPromptAsync(CancellationToken cancellationToken) =>
        SendAsync<AreaPromptDto>(
            token => httpClient.PostAsync("/api/v1/members/me/area-prompt", content: null, token), cancellationToken);

    /// <summary>The names of the places people can choose from.</summary>
    public Task<ApiResult<string[]>> GetPlacesAsync(CancellationToken cancellationToken) =>
        SendAsync<string[]>(token => httpClient.GetAsync("/api/v1/places", token), cancellationToken);

    public Task<ApiResult<ListingSummaryDto[]>> GetListingsAsync(Guid memberId, CancellationToken cancellationToken) =>
        SendAsync<ListingSummaryDto[]>(
            token => httpClient.GetAsync($"/api/v1/listings?memberId={memberId}", token), cancellationToken);

    public Task<ApiResult<NearbyDto>> GetNearbyAsync(
        string place, int radiusKm, ListingKind? kind, bool availableOnly, int page, CancellationToken cancellationToken) =>
        SendAsync<NearbyDto>(
            token => httpClient.GetAsync(
                $"/api/v1/listings/nearby?place={Uri.EscapeDataString(place)}&radiusKm={radiusKm}&page={page}" +
                (kind is null ? "" : $"&kind={kind}") + (availableOnly ? "&availableOnly=true" : ""), token),
            cancellationToken);

    public Task<ApiResult<ListingDto>> GetListingAsync(Guid id, CancellationToken cancellationToken) =>
        SendAsync<ListingDto>(token => httpClient.GetAsync($"/api/v1/listings/{id}", token), cancellationToken);

    /// <summary>Streams a listing photo from the API without buffering the full image in memory.</summary>
    public async Task<PhotoResponse> GetPhotoAsync(
        Guid listingId, Guid photoId, string? ifNoneMatch, CancellationToken cancellationToken)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, $"/api/v1/listings/{listingId}/photos/{photoId}");
        if (!string.IsNullOrWhiteSpace(ifNoneMatch))
            request.Headers.TryAddWithoutValidation("If-None-Match", ifNoneMatch);

        HttpResponseMessage? response = null;
        try
        {
            response = await httpClient.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
            if (response.StatusCode == HttpStatusCode.NotModified)
                return new PhotoResponse(response.StatusCode, response);

            if (response.IsSuccessStatusCode)
            {
                Stream stream = await response.Content.ReadAsStreamAsync(cancellationToken);
                return new PhotoResponse(response.StatusCode, response, stream);
            }

            HttpStatusCode status = response.StatusCode;
            response.Dispose();
            return new PhotoResponse(status);
        }
        catch (Exception error) when (error is HttpRequestException or ExecutionRejectedException)
        {
            response?.Dispose();
            return new PhotoResponse(null);
        }
        catch (TaskCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            response?.Dispose();
            return new PhotoResponse(null);
        }
        catch
        {
            response?.Dispose();
            throw;
        }
    }

    /// <summary>Publishes a listing. Sending the same ID again changes nothing, so it is safe to repeat.</summary>
    public Task<ApiResult<Done>> PublishListingAsync(
        Guid id, ListingKind kind, ListingInput input, CancellationToken cancellationToken) =>
        SendFormAsync($"/api/v1/listings/{id}", input, [("kind", kind.ToString())], cancellationToken);

    /// <summary>Replaces what a listing says, and its photos except those to keep.</summary>
    public Task<ApiResult<Done>> EditListingAsync(Guid id, ListingInput input, CancellationToken cancellationToken) =>
        SendFormAsync(
            $"/api/v1/listings/{id}/details", input,
            input.KeepPhotos.Select(photo => ("keepPhotos", photo.ToString())), cancellationToken);

    public Task<ApiResult<Done>> SetAvailabilityAsync(Guid id, bool isAvailable, CancellationToken cancellationToken) =>
        SendAsync(
            token => httpClient.PutAsJsonAsync($"/api/v1/listings/{id}/availability", new { isAvailable }, token),
            Nothing, cancellationToken);

    public Task<ApiResult<Done>> DeleteListingAsync(Guid id, CancellationToken cancellationToken) =>
        SendAsync(token => httpClient.DeleteAsync($"/api/v1/listings/{id}", token), Nothing, cancellationToken);

    /// <summary>The member's open and accepted requests, whether they made or received them, newest first.</summary>
    /// <param name="listingId">Only for this listing, or null for all.</param>
    /// <param name="cancellationToken">Stops the call.</param>
    public Task<ApiResult<RequestSummaryDto[]>> GetRequestsAsync(Guid? listingId, CancellationToken cancellationToken) =>
        SendAsync<RequestSummaryDto[]>(
            token => httpClient.GetAsync("/api/v1/requests" + (listingId is null ? "" : $"?listingId={listingId}"), token),
            cancellationToken);

    public Task<ApiResult<RequestDto>> GetRequestAsync(Guid id, CancellationToken cancellationToken) =>
        SendAsync<RequestDto>(token => httpClient.GetAsync($"/api/v1/requests/{id}", token), cancellationToken);

    /// <summary>Asks for a listing. Sending the same ID again changes nothing, so it is safe to repeat.</summary>
    public Task<ApiResult<Done>> SendRequestAsync(
        Guid id, Guid listingId, string? purpose, string? timing, int daysOpen, CancellationToken cancellationToken) =>
        SendAsync(
            token => httpClient.PutAsJsonAsync($"/api/v1/requests/{id}", new { listingId, purpose, timing, daysOpen }, token),
            Nothing, cancellationToken);

    public Task<ApiResult<Done>> AnswerRequestAsync(Guid id, bool accept, CancellationToken cancellationToken) =>
        SendAsync(
            token => httpClient.PutAsJsonAsync($"/api/v1/requests/{id}/answer", new { accept }, token), Nothing,
            cancellationToken);

    /// <summary>Keeps a request open for another week.</summary>
    public Task<ApiResult<Done>> ExtendRequestAsync(Guid id, CancellationToken cancellationToken) =>
        SendAsync(
            token => httpClient.PostAsync($"/api/v1/requests/{id}/extension", content: null, token), Nothing, cancellationToken);

    /// <summary>What the two members of an accepted request said and agreed.</summary>
    public Task<ApiResult<ExchangeDto>> GetExchangeAsync(Guid requestId, CancellationToken cancellationToken) =>
        SendAsync<ExchangeDto>(token => httpClient.GetAsync($"/api/v1/exchanges/{requestId}", token), cancellationToken);

    /// <summary>Sends a message. Sending the same ID again changes nothing, so it is safe to repeat.</summary>
    public Task<ApiResult<Done>> SendMessageAsync(
        Guid requestId, Guid messageId, string? text, CancellationToken cancellationToken) =>
        SendAsync(
            token => httpClient.PutAsJsonAsync($"/api/v1/exchanges/{requestId}/messages/{messageId}", new { text }, token),
            Nothing, cancellationToken);

    /// <summary>Proposes terms, in place of any that wait for an answer. Safe to repeat.</summary>
    public Task<ApiResult<Done>> ProposeTermsAsync(
        Guid requestId, Guid messageId, string? inReturn, string? returnBy, CancellationToken cancellationToken) =>
        SendAsync(
            token => httpClient.PutAsJsonAsync(
                $"/api/v1/exchanges/{requestId}/proposals/{messageId}", new { inReturn, returnBy }, token),
            Nothing, cancellationToken);

    public Task<ApiResult<Done>> AcceptTermsAsync(Guid requestId, Guid proposalId, CancellationToken cancellationToken) =>
        SendAsync(
            token => httpClient.PostAsync(
                $"/api/v1/exchanges/{requestId}/proposals/{proposalId}/acceptance", content: null, token),
            Nothing, cancellationToken);

    /// <summary>Ends an exchange before anything changes hands.</summary>
    public Task<ApiResult<Done>> CloseExchangeAsync(Guid requestId, string? reason, CancellationToken cancellationToken) =>
        SendAsync(
            token => httpClient.PostAsJsonAsync($"/api/v1/exchanges/{requestId}/closing", new { reason }, token), Nothing,
            cancellationToken);

    /// <summary>Says that it changed hands, under the agreed terms that the member saw. Safe to repeat.</summary>
    public Task<ApiResult<Done>> ConfirmHandoverAsync(Guid requestId, Guid termsId, CancellationToken cancellationToken) =>
        SendAsync(
            token => httpClient.PutAsJsonAsync($"/api/v1/exchanges/{requestId}/handover", new { termsId }, token), Nothing,
            cancellationToken);

    /// <summary>Takes that back, until the other member has confirmed as well.</summary>
    public Task<ApiResult<Done>> TakeBackHandoverAsync(Guid requestId, CancellationToken cancellationToken) =>
        SendAsync(
            token => httpClient.DeleteAsync($"/api/v1/exchanges/{requestId}/handover", token), Nothing, cancellationToken);

    /// <summary>Confirms that a lent item is back. Safe to repeat.</summary>
    public Task<ApiResult<Done>> ConfirmReturnAsync(Guid requestId, CancellationToken cancellationToken) =>
        SendAsync(
            token => httpClient.PostAsync($"/api/v1/exchanges/{requestId}/return", content: null, token), Nothing, cancellationToken);

    /// <summary>Gives the borrower more time. Safe to repeat.</summary>
    public Task<ApiResult<Done>> ExtendLoanAsync(Guid requestId, string? dueOn, CancellationToken cancellationToken) =>
        SendAsync(
            token => httpClient.PutAsJsonAsync($"/api/v1/exchanges/{requestId}/due-date", new { dueOn }, token), Nothing,
            cancellationToken);

    /// <summary>Publishes or changes the member's review of the other one. Safe to repeat.</summary>
    public Task<ApiResult<Done>> SaveReviewAsync(
        Guid requestId, int? rating, string? comment, CancellationToken cancellationToken) =>
        SendAsync(
            token => httpClient.PutAsJsonAsync($"/api/v1/exchanges/{requestId}/review", new { rating, comment }, token), Nothing,
            cancellationToken);

    /// <summary>What other members wrote about someone.</summary>
    public Task<ApiResult<ReviewsDto>> GetReviewsAsync(Guid memberId, int page, CancellationToken cancellationToken) =>
        SendAsync<ReviewsDto>(
            token => httpClient.GetAsync($"/api/v1/members/{memberId}/reviews?page={page}", token), cancellationToken);

    /// <summary>Everything the member has borrowed, soonest due first.</summary>
    public Task<ApiResult<LoanDto[]>> GetLoansAsync(CancellationToken cancellationToken) =>
        SendAsync<LoanDto[]>(token => httpClient.GetAsync("/api/v1/loans", token), cancellationToken);

    public Task<ApiResult<AlertsDto>> GetAlertsAsync(int page, CancellationToken cancellationToken) =>
        SendAsync<AlertsDto>(token => httpClient.GetAsync($"/api/v1/alerts?page={page}", token), cancellationToken);

    public Task<ApiResult<UnseenDto>> CountUnseenAlertsAsync(CancellationToken cancellationToken) =>
        SendAsync<UnseenDto>(token => httpClient.GetAsync("/api/v1/alerts/unseen", token), cancellationToken);

    public Task<ApiResult<Done>> MarkAlertsSeenAsync(IEnumerable<Guid> ids, CancellationToken cancellationToken) =>
        SendAsync(
            token => httpClient.PostAsJsonAsync("/api/v1/alerts/seen", new { ids }, token), Nothing, cancellationToken);

    public Task<ApiResult<OwnVerificationDto>> GetOwnVerificationAsync(CancellationToken cancellationToken) =>
        SendAsync<OwnVerificationDto>(
            token => httpClient.GetAsync("/api/v1/members/me/verifications", token), cancellationToken);

    /// <summary>Sends evidence of who the member is or where they live. Safe to repeat with the same ID.</summary>
    /// <param name="fullName">The name on their account, for the administrator to compare.</param>
    public Task<ApiResult<Done>> SendEvidenceAsync(
        Guid id, VerificationKind? kind, string? fullName, IReadOnlyList<IFormFile> photos, CancellationToken cancellationToken) =>
        SendAsync(
            async token =>
            {
                using var form = new MultipartFormDataContent();
                form.Add(new StringContent(kind?.ToString() ?? ""), "kind");
                form.Add(new StringContent(fullName ?? ""), "fullName");
                await AddPhotosAsync(form, photos, token);
                return await httpClient.PutAsync($"/api/v1/members/me/verifications/{id}", form, token);
            },
            Nothing, cancellationToken);

    public Task<ApiResult<Done>> WithdrawEvidenceAsync(Guid id, CancellationToken cancellationToken) =>
        SendAsync(
            token => httpClient.DeleteAsync($"/api/v1/members/me/verifications/{id}", token), Nothing, cancellationToken);

    public Task<ApiResult<VerificationQueueDto>> GetVerificationsAsync(int page, CancellationToken cancellationToken) =>
        SendAsync<VerificationQueueDto>(
            token => httpClient.GetAsync($"/api/v1/verifications?page={page}", token), cancellationToken);

    public Task<ApiResult<VerificationDto>> GetVerificationAsync(Guid id, CancellationToken cancellationToken) =>
        SendAsync<VerificationDto>(token => httpClient.GetAsync($"/api/v1/verifications/{id}", token), cancellationToken);

    /// <summary>Reads a picture that a member sent as evidence. The API records each call for good.</summary>
    public Task<ApiResult<byte[]>> GetEvidenceAsync(Guid id, Guid pictureId, CancellationToken cancellationToken) =>
        SendAsync<byte[]>(
            token => httpClient.GetAsync($"/api/v1/verifications/{id}/pictures/{pictureId}", token),
            async (content, token) => await content.ReadAsByteArrayAsync(token), cancellationToken);

    public Task<ApiResult<Done>> DecideVerificationAsync(
        Guid id, bool isApproved, string? reason, CancellationToken cancellationToken) =>
        SendAsync(
            token => httpClient.PostAsJsonAsync($"/api/v1/verifications/{id}/decision", new { isApproved, reason }, token),
            Nothing, cancellationToken);

    /// <summary>The signed-in account, as the API sees it.</summary>
    public Task<ApiResult<AccountDto>> GetAccountAsync(CancellationToken cancellationToken) =>
        SendAsync<AccountDto>(token => httpClient.GetAsync("/api/v1/me", token), cancellationToken);

    /// <summary>Reports something to the moderators. Safe to repeat with the same ID.</summary>
    public Task<ApiResult<ReportReceivedDto>> SendReportAsync(
        Guid id, ReportSubject subjectType, Guid subjectId, ReportReason? reason, string? details,
        CancellationToken cancellationToken) =>
        SendAsync<ReportReceivedDto>(
            token => httpClient.PutAsJsonAsync($"/api/v1/reports/{id}", new
            {
                subjectType = subjectType.ToString(),
                subjectId,
                reason = reason?.ToString(),
                details
            }, token),
            cancellationToken);

    public Task<ApiResult<OwnCaseDto>> GetOwnCaseAsync(Guid id, CancellationToken cancellationToken) =>
        SendAsync<OwnCaseDto>(token => httpClient.GetAsync($"/api/v1/reports/cases/{id}", token), cancellationToken);

    public Task<ApiResult<QueueDto>> GetCasesAsync(bool closed, int page, CancellationToken cancellationToken) =>
        SendAsync<QueueDto>(
            token => httpClient.GetAsync($"/api/v1/moderation/cases?closed={(closed ? "true" : "false")}&page={page}", token),
            cancellationToken);

    public Task<ApiResult<CaseDto>> GetCaseAsync(Guid id, CancellationToken cancellationToken) =>
        SendAsync<CaseDto>(token => httpClient.GetAsync($"/api/v1/moderation/cases/{id}", token), cancellationToken);

    public Task<ApiResult<Done>> RankCaseAsync(Guid id, Severity? severity, CancellationToken cancellationToken) =>
        SendAsync(
            token => httpClient.PutAsJsonAsync(
                $"/api/v1/moderation/cases/{id}/severity", new { severity = severity?.ToString() }, token),
            Nothing, cancellationToken);

    /// <summary>Reads a reported conversation. The API records each call for good.</summary>
    public Task<ApiResult<ReadMessageDto[]>> OpenConversationAsync(Guid caseId, CancellationToken cancellationToken) =>
        SendAsync<ReadMessageDto[]>(
            token => httpClient.PostAsync($"/api/v1/moderation/cases/{caseId}/conversation", null, token), cancellationToken);

    /// <param name="reportCount">How many reports the moderator saw.</param>
    public Task<ApiResult<Done>> CloseCaseAsync(
        Guid id, CaseOutcome? outcome, string? note, int reportCount, CancellationToken cancellationToken) =>
        SendAsync(
            token => httpClient.PostAsJsonAsync(
                $"/api/v1/moderation/cases/{id}/closing", new { outcome = outcome?.ToString(), note, reportCount }, token),
            Nothing, cancellationToken);

    /// <summary>What moderators passed on for an administrator to decide, longest waiting first.</summary>
    public Task<ApiResult<QueueDto>> GetEscalationsAsync(int page, CancellationToken cancellationToken) =>
        SendAsync<QueueDto>(
            token => httpClient.GetAsync($"/api/v1/moderation/escalations?page={page}", token), cancellationToken);

    /// <summary>Closes a case that a moderator passed on, without suspending the member.</summary>
    public Task<ApiResult<Done>> DeclineSuspensionAsync(Guid caseId, string? note, CancellationToken cancellationToken) =>
        SendAsync(
            token => httpClient.PostAsJsonAsync($"/api/v1/moderation/cases/{caseId}/review", new { note }, token), Nothing,
            cancellationToken);

    public Task<ApiResult<OwnSuspensionDto>> GetOwnSuspensionAsync(CancellationToken cancellationToken) =>
        SendAsync<OwnSuspensionDto>(token => httpClient.GetAsync("/api/v1/members/me/suspension", token), cancellationToken);

    public Task<ApiResult<RunningSuspensionsDto>> GetSuspensionsAsync(int page, CancellationToken cancellationToken) =>
        SendAsync<RunningSuspensionsDto>(
            token => httpClient.GetAsync($"/api/v1/suspensions?page={page}", token), cancellationToken);

    public Task<ApiResult<SuspensionHistoryDto>> GetSuspensionHistoryAsync(Guid memberId, CancellationToken cancellationToken) =>
        SendAsync<SuspensionHistoryDto>(
            token => httpClient.GetAsync($"/api/v1/members/{memberId}/suspensions", token), cancellationToken);

    /// <summary>Suspends a member. Safe to repeat with the same ID.</summary>
    /// <param name="caseId">The report that led to it, or null.</param>
    public Task<ApiResult<Done>> SuspendAsync(
        Guid id, Guid memberId, string? reason, string? privateNote, Guid? caseId, CancellationToken cancellationToken) =>
        SendAsync(
            token => httpClient.PutAsJsonAsync($"/api/v1/suspensions/{id}", new { memberId, reason, privateNote, caseId }, token),
            Nothing, cancellationToken);

    public Task<ApiResult<Done>> ReinstateAsync(Guid id, CancellationToken cancellationToken) =>
        SendAsync(
            token => httpClient.PostAsync($"/api/v1/suspensions/{id}/ending", content: null, token), Nothing, cancellationToken);

    private Task<ApiResult<Done>> SendFormAsync(
        string address, ListingInput input, IEnumerable<(string Name, string Value)> others,
        CancellationToken cancellationToken) =>
        SendAsync(
            async token =>
            {
                using var form = new MultipartFormDataContent();
                foreach ((string name, string? value) in others.Select(field => (field.Name, (string?)field.Value)).Concat(
                         [
                             ("title", input.Title), ("description", input.Description), ("quantity", input.Quantity),
                             ("useBy", input.UseBy), ("place", input.Place)
                         ]))
                    form.Add(new StringContent(value ?? ""), name);
                await AddPhotosAsync(form, input.Photos, token);
                return await httpClient.PutAsync(address, form, token);
            },
            Nothing, cancellationToken);

    private static async Task AddPhotosAsync(
        MultipartFormDataContent form, IEnumerable<IFormFile> photos, CancellationToken cancellationToken)
    {
        foreach (IFormFile photo in photos)
        {
            // In memory, because the call may be repeated and a stream can be read only once.
            using var copy = new MemoryStream();
            await photo.CopyToAsync(copy, cancellationToken);
            var file = new ByteArrayContent(copy.ToArray());
            file.Headers.ContentType = new MediaTypeHeaderValue("application/octet-stream");
            form.Add(file, "photos", "photo");
        }
    }

    private static Task<Done?> Nothing(HttpContent content, CancellationToken cancellationToken) =>
        Task.FromResult<Done?>(Done.Value);

    private static Task<ApiResult<T>> SendAsync<T>(
        Func<CancellationToken, Task<HttpResponseMessage>> send, CancellationToken cancellationToken) where T : class =>
        SendAsync(send, (content, token) => content.ReadFromJsonAsync<T>(token), cancellationToken);

    private static async Task<ApiResult<T>> SendAsync<T>(
        Func<CancellationToken, Task<HttpResponseMessage>> send, Func<HttpContent, CancellationToken, Task<T?>> read,
        CancellationToken cancellationToken) where T : class
    {
        try
        {
            using HttpResponseMessage response = await send(cancellationToken);
            return new ApiResult<T>(
                response.StatusCode,
                response.IsSuccessStatusCode ? await read(response.Content, cancellationToken) : null,
                response.StatusCode == HttpStatusCode.BadRequest
                    ? (await response.Content.ReadFromJsonAsync<Problem>(cancellationToken))?.Errors
                    : null);
        }
        catch (Exception error) when (error is HttpRequestException or JsonException or ExecutionRejectedException)
        {
            return new ApiResult<T>(null, null);
        }
        catch (TaskCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return new ApiResult<T>(null, null);
        }
    }

    private sealed record Problem(Dictionary<string, string[]>? Errors);
}
