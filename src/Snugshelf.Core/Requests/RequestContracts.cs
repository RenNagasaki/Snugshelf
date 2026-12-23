using Snugshelf.Core.Catalogue;
using Snugshelf.Core.Entities;
using Snugshelf.Core.Events;
using Snugshelf.Core.Items;
using Snugshelf.Core.Problems;

namespace Snugshelf.Core.Requests;

/// <summary>
/// A result with an HTTP status and code for the endpoints, like <c>ItemResult</c> in Metadata; <see cref="Message"/> is the
/// English <c>title</c>, <see cref="Text"/> and <see cref="Fields"/> the server text and failing form fields (D173).
/// </summary>
public sealed record RequestResult<T>(T? Value, int Status, string? Code = null, string? Message = null,
    ProblemText? Text = null, IReadOnlyList<ProblemField>? Fields = null) : IProblemOutcome
{
    public static RequestResult<T> Ok(T value) => new(value, 200);

    public static RequestResult<T> Fail(int status, string code, string message) => new(default, status, code, message);

    public static RequestResult<T> Fail(int status, string code, string message, ProblemText? text, IReadOnlyList<ProblemField>? fields = null) =>
        new(default, status, code, message, text, fields);

    /// <summary>The same failure for another value type, with its text and fields.</summary>
    public static RequestResult<T> FailFrom(IProblemOutcome failure)
    {
        ArgumentNullException.ThrowIfNull(failure);
        return new(default, failure.Status, failure.Code, failure.Message, failure.Text, failure.Fields);
    }
}

/// <summary>The caller with the effective role of the principal (D138: an API key of an admin is not an admin).</summary>
public sealed record RequestActor(Guid UserId, bool IsAdmin);

public enum RequestScope
{
    Mine,
    All,
}

/// <summary>
/// <c>POST /requests</c>. Target, profile, root folder and tags need the advanced right. <see cref="CatalogueId"/> is
/// parsed by the service (invalid: 400 <c>discover.id_invalid</c>).
/// </summary>
public sealed record RequestCreate(
    DiscoverKind Kind,
    string CatalogueId,
    bool Is4K,
    IReadOnlyList<int>? Seasons = null,
    Guid? TargetId = null,
    int? QualityProfileId = null,
    string? RootFolderPath = null,
    IReadOnlyList<int>? Tags = null);

/// <summary><c>POST /requests/{id}/approve</c>: optional changes before sending.</summary>
public sealed record RequestDecision(
    long Version,
    Guid? TargetId = null,
    int? QualityProfileId = null,
    string? RootFolderPath = null,
    IReadOnlyList<int>? Tags = null,
    IReadOnlyList<int>? Seasons = null);

/// <summary><c>POST /requests/{id}/decline</c>.</summary>
public sealed record RequestDecline(long Version, string? Reason = null);

/// <summary>
/// A request for the API. <see cref="UserName"/> and the *arr values are filled for the owner and admins;
/// <see cref="VisibleToYou"/> tells the owner whether an available title is in a library they can see.
/// </summary>
public sealed record RequestView(
    Guid Id,
    Guid UserId,
    string? UserName,
    DiscoverKind Kind,
    CatalogueId CatalogueId,
    string Title,
    int? Year,
    string? PosterUrl,
    bool Is4K,
    IReadOnlyList<int>? Seasons,
    MediaRequestStatus Status,
    Guid? TargetId,
    string? TargetName,
    bool TargetFallback,
    int? QualityProfileId,
    string? RootFolderPath,
    IReadOnlyList<int>? Tags,
    string? FailureCode,
    Guid? DecidedByUserId,
    DateTimeOffset? DecidedAt,
    string? DeclineReason,
    DateTimeOffset CreatedAt,
    DateTimeOffset? SentAt,
    DateTimeOffset? AvailableAt,
    double? Progress,
    bool VisibleToYou,
    long Version);

public sealed record RequestPage(IReadOnlyList<RequestView> Items, int Page, int Total);

/// <summary>An option of an *arr instance: a quality profile or a tag.</summary>
public sealed record ArrOption(int Id, string Name);

/// <summary>A request target with the live options of its instance (advanced right); never base URL or key.</summary>
public sealed record RequestTargetOptions(
    Guid TargetId,
    string Name,
    bool IsDefault,
    int QualityProfileId,
    string RootFolderPath,
    IReadOnlyList<int> Tags,
    IReadOnlyList<ArrOption> QualityProfiles,
    IReadOnlyList<string> RootFolders,
    IReadOnlyList<ArrOption> AvailableTags,
    string? Error);

public sealed record RequestOptions(IReadOnlyList<RequestTargetOptions> Targets);

/// <summary>The request flow (D146, REQUESTS). Implemented in Integrations.</summary>
public interface IRequestService
{
    Task<RequestResult<RequestView>> CreateAsync(RequestActor actor, RequestCreate input, CancellationToken cancellationToken);

    Task<RequestResult<RequestView>> ApproveAsync(RequestActor actor, Guid requestId, RequestDecision input, CancellationToken cancellationToken);

    Task<RequestResult<RequestView>> DeclineAsync(RequestActor actor, Guid requestId, RequestDecline input, CancellationToken cancellationToken);

    Task<RequestResult<RequestView>> RetryAsync(RequestActor actor, Guid requestId, CancellationToken cancellationToken);

    Task<RequestResult<bool>> CancelAsync(RequestActor actor, Guid requestId, CancellationToken cancellationToken);

    Task<RequestResult<RequestPage>> ListAsync(RequestActor actor, RequestScope scope, MediaRequestStatus? status, int page, CancellationToken cancellationToken);

    Task<RequestResult<RequestView>> GetAsync(RequestActor actor, Guid requestId, CancellationToken cancellationToken);

    Task<RequestResult<RequestOptions>> OptionsAsync(RequestActor actor, DiscoverKind kind, bool is4K, CancellationToken cancellationToken);

    /// <summary>
    /// The sync's resend of an <c>Approved</c> request (system call, no viewer): sends only when the row is still
    /// <c>Approved</c> under the title lock, otherwise does nothing. Returns the status afterwards, <c>null</c> when gone.
    /// </summary>
    Task<MediaRequestStatus?> ResendAsync(Guid requestId, CancellationToken cancellationToken);
}

public sealed record RequestSendResult(bool Success, Guid? ServiceId, string? EntryKey, string? FailureCode, string? Message)
{
    public static RequestSendResult Sent(Guid serviceId, string entryKey) => new(true, serviceId, entryKey, null, null);

    public static RequestSendResult Failed(string code, string message) => new(false, null, null, code, message);
}

/// <summary>Queue records of the entries of sent requests and of held entries, in memory (D146, D148).</summary>
public interface IRequestDownloads
{
    IReadOnlyCollection<RequestDownload> Current { get; }
}

/// <summary>The request sync (timer <c>request-sync</c>); <see cref="Trigger"/> asks for a run soon (webhook).</summary>
public interface IRequestSync
{
    void Trigger();
}

/// <summary>The holdings sync (timer <c>arr-library-sync</c>, D148); <see cref="Trigger"/> asks for a run soon.</summary>
public interface IHoldingsSync
{
    void Trigger();
}

/// <summary>Local presence of a title in one quality: the title and, with aired episodes, each season.</summary>
public sealed record TitlePresence(LocalPresence Title, IReadOnlyDictionary<int, LocalPresence> Seasons, Guid? ItemId)
{
    public static TitlePresence None { get; } = new(LocalPresence.None, new Dictionary<int, LocalPresence>(), null);
}

/// <summary>Local presence for requests (Metadata). A <c>null</c> viewer is the system view over every library.</summary>
public interface IRequestAvailabilityCheck
{
    /// <summary>
    /// With <paramref name="airedEpisodes"/> (season to aired episode numbers) each listed season follows the exact
    /// rule; without it a show follows the card rule.
    /// </summary>
    Task<TitlePresence> PresenceAsync(
        ItemViewer? viewer, DiscoverKind kind, CatalogueId catalogueId, bool is4K,
        IReadOnlyDictionary<int, IReadOnlyCollection<int>>? airedEpisodes, CancellationToken cancellationToken);
}

public sealed record DiscoverSeason(int Number, string? Name, int EpisodeCount, DateOnly? AirDate, IReadOnlyList<int>? AiredEpisodes = null);

/// <summary>
/// A catalogue title for a request; <see cref="AlternateIds"/> are further ids of the title (provider id to key, shows:
/// <c>tvdb</c>), <c>null</c> = none. <see cref="IsAnime"/> follows the Discover anime rule (genre 16, Japanese).
/// </summary>
public sealed record DiscoverTitle(
    DiscoverKind Kind,
    CatalogueId CatalogueId,
    string Title,
    int? Year,
    string? Overview,
    string? PosterPath,
    IReadOnlyDictionary<string, string>? AlternateIds,
    bool IsAnime,
    IReadOnlyList<DiscoverSeason> Seasons);

/// <summary>
/// Catalogue titles for requests (Metadata). Invalid id: 400 <c>discover.id_invalid</c>; not found or a provider no
/// catalogue serves: 404 <c>discover.not_found</c>; catalogue down: 503.
/// </summary>
public interface IDiscoverTitles
{
    Task<RequestResult<DiscoverTitle>> GetTitleAsync(DiscoverKind kind, CatalogueId catalogueId, bool includeAiredEpisodes, CancellationToken cancellationToken);
}

/// <summary>Puts a requested title on the requester's watchlist (Metadata, D127 paths); an existing entry stays.</summary>
public interface IWatchlistWriter
{
    Task AddAsync(ItemViewer viewer, DiscoverTitle title, CancellationToken cancellationToken);
}

/// <summary>A stored poster of a catalogue provider: the provider id and its stored value (TMDB: <c>/abc.jpg</c>, else the image key).</summary>
public sealed record PosterRef(string Provider, string Stored);

/// <summary>Signed URLs of catalogue posters for one viewer, as Discover signs them (Metadata, D127, D169 (9)).</summary>
public interface IDiscoverPosterUrls
{
    /// <summary>Poster to relative URL; posters that are no valid stored image of their provider are left out.</summary>
    Task<IReadOnlyDictionary<PosterRef, string>> SignAsync(Guid viewerId, IEnumerable<PosterRef?> posters, CancellationToken cancellationToken);
}

/// <summary>Request rights of the viewer for the dialog.</summary>
public sealed record RequestRightsView(
    bool CanRequest,
    bool CanRequest4K,
    bool CanRequestAdvanced,
    bool AutoApprove,
    bool AutoApprove4K,
    int? MovieQuotaRemaining,
    int? ShowQuotaRemaining,
    bool HasDefaultTarget,
    bool HasDefault4KTarget);

public sealed record DiscoverSeasonView(int Number, string? Name, int EpisodeCount, DateOnly? AirDate, QualityState Standard, QualityState Uhd);

/// <summary>
/// <c>GET /discover/{kind}/{catalogueId}</c>: what the request dialog needs. <see cref="Requestable"/>: an active request
/// backend serves the title's catalogue provider and kind (<see cref="RequestableTitles"/>).
/// </summary>
public sealed record DiscoverTitleView(
    DiscoverKind Kind,
    CatalogueId CatalogueId,
    string Title,
    int? Year,
    string? Overview,
    string? PosterUrl,
    Guid? ItemId,
    bool Watchlist,
    Availability Availability,
    IReadOnlyList<DiscoverSeasonView> Seasons,
    RequestRightsView Rights)
{
    // Not positional: the property keeps its optional place in the OpenAPI schema (API unchanged).
    public bool Requestable { get; init; }
}

/// <summary>Client event <c>request-changed</c>: to the owner and admins. <c>cancelled</c> only as event, the row is gone.</summary>
public sealed record RequestChangedClientEvent(Guid UserId, Guid RequestId, string Status) : IClientEvent
{
    public const string Cancelled = "cancelled";

    public string EventType => ClientEventTypes.RequestChanged;

    public object Data => new { requestId = RequestId, userId = UserId, status = Status };

    public static string StatusOf(MediaRequestStatus status) => status switch
    {
        MediaRequestStatus.Pending => "pending",
        MediaRequestStatus.Approved => "approved",
        MediaRequestStatus.Sent => "sent",
        MediaRequestStatus.Available => "available",
        MediaRequestStatus.Declined => "declined",
        _ => "failed",
    };
}
