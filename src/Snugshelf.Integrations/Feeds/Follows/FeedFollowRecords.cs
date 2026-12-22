using System.Text.Json;

namespace Snugshelf.Integrations.Feeds.Follows;

/// <summary>
/// A follow of the caller: the followed source's title, thumbnail (as the source returned it) and addon id;
/// <see cref="Available"/> = the addon serves its feed source now (ADDONS.md 9.2).
/// </summary>
public sealed record FeedFollowView(
    Guid Id,
    Guid LibraryId,
    Guid FeedSourceId,
    string AddonId,
    string Title,
    string? ThumbnailUrl,
    bool Available,
    DateTimeOffset CreatedAt);

/// <summary>The caller's follows of one library, by title.</summary>
public sealed record FeedFollowList(IReadOnlyList<FeedFollowView> Items);

/// <summary>Body of <c>followFeed</c>: what the user typed and optionally the addon id of the source to ask.</summary>
public sealed record FeedFollowInput(string? Input = null, string? Source = null);

/// <summary>A follow after <c>followFeed</c>; <see cref="Created"/> = the follow is new (201), else it existed (200).</summary>
public sealed record FeedFollowed(FeedFollowView Follow, bool Created);

/// <summary>
/// A feed entry with the caller's state. <see cref="Available"/> false = the source no longer lists it (the entries list
/// leaves such entries out; state and the entry itself stay reachable).
/// </summary>
public sealed record FeedEntryView(
    Guid Id,
    Guid FeedSourceId,
    string AddonId,
    string SourceTitle,
    string Title,
    DateTimeOffset PublishedAt,
    string? ThumbnailUrl,
    bool Available,
    bool Watched,
    int? PositionSeconds);

/// <summary>One page of entries, newest first; <see cref="NextCursor"/> <c>null</c> = last page.</summary>
public sealed record FeedEntryPage(IReadOnlyList<FeedEntryView> Items, string? NextCursor);

/// <summary>Body of <c>setFeedEntryState</c>: <c>null</c> keeps a field; <c>watched: false</c> clears the watched flag.</summary>
public sealed record FeedEntryStateInput(bool? Watched = null, int? PositionSeconds = null);

/// <summary>The caller's stored state of an entry after a change.</summary>
public sealed record FeedEntryStateView(Guid EntryId, bool Watched, int? PositionSeconds);

/// <summary>How an entry plays: one of the addon's engines and the JSON object the engine reads.</summary>
public sealed record FeedPlayTargetView(Guid EntryId, string Engine, JsonElement Parameters);
