namespace Snugshelf.Addons.Abstractions.Feeds;

/// <summary>
/// A feed source (contract 1.6.0, ADDONS.md 1.1 and 6.3): external channels with entries users follow and watch. At most
/// one per addon, registered with <c>IAddonBuilder.AddFeedSource</c> under a name (<see cref="FeedRules.SourceNamePattern"/>),
/// listed in the manifest's <c>contributes.feedSources</c>, label <c>feedSources.&lt;name&gt;</c> in <c>en</c>. The host
/// owns the rows (<c>FeedSource</c>, <c>FeedFollow</c>, <c>FeedEntry</c>, <c>FeedEntryState</c>), the fetch job, the follow,
/// entry, state and play endpoints, the core feed view, export and user deletion; the source only resolves, fetches and
/// names the playback target. States are keyed by the addon id and the entry external id, so an addon's entry external
/// ids are unique within the addon.
/// <para>The host reads <see cref="LibraryTypes"/> once at load. Calls run in a scope per call with a time limit (10 s for a
/// resolve, 30 s for a fetch, 5 s for a play target). An exception, the time limit or a value outside <see cref="FeedRules"/>
/// counts as a failed addon call and raises <c>addon.handler_failed</c>: a failed fetch counts a failed run and keeps the
/// rows, a failed resolve or play target answers 502 <c>feed.source_failed</c>.</para>
/// </summary>
public interface IFeedSource
{
    /// <summary>
    /// The library types whose libraries get feeds from this source, at least one: types without items and without an own
    /// library view (built-in types, types of addons earlier in load order or this addon's own). Libraries of such a type get
    /// the core feed view.
    /// </summary>
    IReadOnlyList<string> LibraryTypes { get; }

    /// <summary>Resolves a user's input to a feed of this source.</summary>
    Task<FeedResolution> ResolveAsync(FeedResolveQuery query, CancellationToken cancellationToken);

    /// <summary>
    /// Fetches a feed's entries. A <c>FeedSource</c> row is shared by every follower and fetched without a user: a feed
    /// whose content differs per user must resolve (<see cref="ResolveAsync"/> gets the user id) to an external id unique
    /// to that user.
    /// </summary>
    Task<FeedFetchResult> FetchAsync(FeedFetchContext context, CancellationToken cancellationToken);

    /// <summary>The playback target of an entry, <c>null</c> when the entry is gone.</summary>
    Task<FeedPlayTarget?> GetPlayTargetAsync(FeedPlayQuery query, CancellationToken cancellationToken);
}
