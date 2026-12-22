namespace Snugshelf.Addons.Abstractions.Feeds;

/// <summary>
/// What a user typed to follow a feed (a URL, a handle, an id; 1 to 2048 characters without control characters, checked
/// by the host), the user and the user's language.
/// </summary>
public sealed record FeedResolveQuery(string Input, Guid UserId, string Language);

/// <summary>The kind of a <see cref="FeedResolution"/>.</summary>
public enum FeedResolutionStatus
{
    Found,
    NotFound,
    Invalid,
}

/// <summary>
/// The answer of <see cref="IFeedSource.ResolveAsync"/>: <see cref="Found"/> with the feed's external id
/// (<see cref="FeedRules.ExternalIdPattern"/>), title and optional thumbnail URL; <see cref="NotFound"/> when the input
/// names no feed of this source; <see cref="Invalid"/> with a local code (<see cref="FeedRules.FailureCodePattern"/>) when
/// the input is malformed for this source.
/// </summary>
public sealed record FeedResolution
{
    private FeedResolution(FeedResolutionStatus status, string? externalId, string? title, string? thumbnailUrl, string? code)
    {
        Status = status;
        ExternalId = externalId;
        Title = title;
        ThumbnailUrl = thumbnailUrl;
        Code = code;
    }

    public FeedResolutionStatus Status { get; }

    public string? ExternalId { get; }

    public string? Title { get; }

    public string? ThumbnailUrl { get; }

    public string? Code { get; }

    public static FeedResolution Found(string externalId, string title, string? thumbnailUrl = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(externalId);
        ArgumentException.ThrowIfNullOrWhiteSpace(title);
        return new FeedResolution(FeedResolutionStatus.Found, externalId, title, thumbnailUrl, null);
    }

    public static FeedResolution NotFound() => new(FeedResolutionStatus.NotFound, null, null, null, null);

    public static FeedResolution Invalid(string code)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(code);
        return new FeedResolution(FeedResolutionStatus.Invalid, null, null, null, code);
    }
}

/// <summary>
/// What <see cref="IFeedSource.FetchAsync"/> fetches: the feed's external id, the fetch state JSON the source returned
/// last time (<c>null</c> before the first fetch or after the source cleared it) and the time of the last successful fetch.
/// </summary>
public sealed record FeedFetchContext(string ExternalId, string? FetchState, DateTimeOffset? LastFetchedAt);

/// <summary>
/// One entry of a feed: external id (<see cref="FeedRules.ExternalIdPattern"/>, unique within the addon), title
/// (1 to 500 characters), publication time (stored in UTC; a time more than one day after the fetch is clamped to the
/// fetch time) and an optional thumbnail URL.
/// </summary>
public sealed record FeedEntryData(string ExternalId, string Title, DateTimeOffset PublishedAt, string? ThumbnailUrl);

/// <summary>
/// The result of a fetch. <see cref="Title"/> and <see cref="ThumbnailUrl"/> update the feed when not <c>null</c>;
/// <see cref="Entries"/> holds at most <see cref="FeedRules.MaxEntriesPerFetch"/> entries without an external id twice;
/// <see cref="FetchState"/> is stored for the next fetch (<c>null</c> clears it, at most
/// <see cref="FeedRules.MaxFetchStateLength"/> characters of JSON). <see cref="Complete"/> says the entries are every entry
/// the feed lists today: stored entries missing from it are marked unavailable (and cleared when they come back); an
/// incremental result (<c>false</c>) marks nothing.
/// </summary>
public sealed record FeedFetchResult(string? Title, string? ThumbnailUrl, IReadOnlyList<FeedEntryData> Entries, string? FetchState, bool Complete);

/// <summary>Which entry a user wants to play: the feed's and the entry's external ids and the user.</summary>
public sealed record FeedPlayQuery(string SourceExternalId, string EntryExternalId, Guid UserId);

/// <summary>
/// How an entry plays: <see cref="Engine"/> is one of the addon's <c>contributes.engines</c> (checked per call),
/// <see cref="ParametersJson"/> a JSON object the engine reads (for example a media URL).
/// </summary>
public sealed record FeedPlayTarget(string Engine, string ParametersJson);
