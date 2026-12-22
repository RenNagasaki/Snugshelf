using System.Globalization;
using System.Text.Json.Nodes;
using Snugshelf.Addons.Abstractions.Feeds;
using Snugshelf.Addons.Abstractions.LibraryTypes;
using Snugshelf.Addons.Abstractions.Store;

namespace Snugshelf.Addons.Fixtures.Full;

/// <summary>
/// The feed source <c>fullfeed</c> (contract 1.6.0) for libraries of <see cref="CastsLibraryType"/>. The input
/// <c>feed:&lt;n&gt;</c> resolves to the feed <c>feed-&lt;n&gt;</c> (title <c>Feed &lt;n&gt;</c> unless the store sets one),
/// any other input is not found. A fetch returns the feed's store row (<see cref="FeedKey"/>, written through
/// <c>PUT feeds/{feed}</c> and its entry routes) with entry external ids <c>feed-&lt;n&gt;.&lt;entryId&gt;</c> and the fetch
/// state <c>{"fetch":k}</c>, k one more than the state it got; it counts <see cref="FetchCounter"/> and keeps the last
/// context under <c>last:fullfeed-fetch</c>. A stored entry plays with <see cref="Engines.AudioPlayer"/> and
/// <c>{"url":"https://media.example.org/fullfeed/&lt;n&gt;/&lt;entryId&gt;.mp3"}</c>, a missing one is gone (<c>null</c>).
/// </summary>
public sealed class FullFeedSource(IAddonStore store, ServiceModes modes, TimeProvider time) : IFeedSource
{
    public const string Name = "fullfeed";
    public const string InputPrefix = "feed:";
    public const string ExternalIdPrefix = "feed-";
    public const string ThumbnailPrefix = "https://images.example.org/feeds/";
    public const string MediaPrefix = "https://media.example.org/fullfeed/";
    public const string InvalidCode = "bad-input";
    public const string BadCode = "Bad Code!";
    public const string FetchCounter = "fullfeed-fetch";

    public const string ResolveMember = "fullfeed.resolve";
    public const string FetchMember = "fullfeed.fetch";
    public const string PlayMember = "fullfeed.play";

    /// <summary>A native engine the manifest does not declare (mode <see cref="ServiceModes.BadEngine"/>).</summary>
    public const string UndeclaredEngine = Engines.VideoPlayer;

    /// <summary>The store row of feed <c>n</c>: a <see cref="FullFeed"/>.</summary>
    public static string FeedKey(int feed) => "fullfeed:feed:" + feed.ToString(CultureInfo.InvariantCulture);

    public static string ExternalIdOf(int feed) => ExternalIdPrefix + feed.ToString(CultureInfo.InvariantCulture);

    public static string EntryExternalId(int feed, string entryId) => ExternalIdOf(feed) + "." + entryId;

    public IReadOnlyList<string> LibraryTypes { get; } = [CastsLibraryType.Name];

    public async Task<FeedResolution> ResolveAsync(FeedResolveQuery query, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(query);
        switch (await modes.ApplyAsync(ResolveMember, time, cancellationToken))
        {
            case ServiceModes.BadKey:
                return FeedResolution.Invalid(BadCode);
            case ServiceModes.Invalid:
                return FeedResolution.Invalid(InvalidCode);
        }
        if (!query.Input.StartsWith(InputPrefix, StringComparison.Ordinal) || ParseNumber(query.Input[InputPrefix.Length..]) is not { } feed)
            return FeedResolution.NotFound();
        var stored = await ServiceState.ReadAsync<FullFeed>(store, FeedKey(feed), cancellationToken);
        return FeedResolution.Found(ExternalIdOf(feed), stored?.Title ?? DefaultTitle(feed),
            ThumbnailPrefix + feed.ToString(CultureInfo.InvariantCulture) + ".png");
    }

    public async Task<FeedFetchResult> FetchAsync(FeedFetchContext context, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        var bad = await modes.BehaveAsync(FetchMember, time, cancellationToken);
        await FixtureState.IncrementAsync(store, FetchCounter, cancellationToken);
        await FixtureState.SetLastAsync(store, FetchCounter, new FullFeedFetchSeen(context.ExternalId, context.FetchState, context.LastFetchedAt),
            cancellationToken);
        var state = new JsonObject { ["fetch"] = FetchNumber(context.FetchState) + 1 }.ToJsonString();
        var feed = FeedOf(context.ExternalId);
        var stored = feed is { } n ? await ServiceState.ReadAsync<FullFeed>(store, FeedKey(n), cancellationToken) : null;
        List<FeedEntryData> entries = [.. (stored?.Entries ?? []).Select(e => new FeedEntryData(EntryExternalId(feed!.Value, e.EntryId), e.Title, e.PublishedAt, e.ThumbnailUrl))];
        if (bad)
            entries.Insert(0, new FeedEntryData(ServiceModes.InvalidKey, "Bad", time.GetUtcNow(), null));
        return new FeedFetchResult(stored?.Title, null, entries, state, stored?.Complete ?? true);
    }

    public async Task<FeedPlayTarget?> GetPlayTargetAsync(FeedPlayQuery query, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(query);
        var mode = await modes.ApplyAsync(PlayMember, time, cancellationToken);
        if (FeedOf(query.SourceExternalId) is not { } feed || !query.EntryExternalId.StartsWith(query.SourceExternalId + ".", StringComparison.Ordinal))
            return null;
        var entryId = query.EntryExternalId[(query.SourceExternalId.Length + 1)..];
        var stored = await ServiceState.ReadAsync<FullFeed>(store, FeedKey(feed), cancellationToken);
        if (stored?.Entries.Any(e => e.EntryId == entryId) != true)
            return null;
        var parameters = new JsonObject { ["url"] = $"{MediaPrefix}{feed.ToString(CultureInfo.InvariantCulture)}/{entryId}.mp3" }.ToJsonString();
        return mode switch
        {
            ServiceModes.BadKey => new FeedPlayTarget(Engines.AudioPlayer, "[]"),
            ServiceModes.BadEngine => new FeedPlayTarget(UndeclaredEngine, parameters),
            _ => new FeedPlayTarget(Engines.AudioPlayer, parameters),
        };
    }

    public static string DefaultTitle(int feed) => "Feed " + feed.ToString(CultureInfo.InvariantCulture);

    /// <summary>A feed number: 1 to 9 digits without a leading zero.</summary>
    public static int? ParseNumber(string? text) =>
        text is { Length: >= 1 and <= 9 } && text[0] != '0' && text.All(char.IsAsciiDigit) ? int.Parse(text, CultureInfo.InvariantCulture) : null;

    private static int? FeedOf(string externalId) =>
        externalId.StartsWith(ExternalIdPrefix, StringComparison.Ordinal) ? ParseNumber(externalId[ExternalIdPrefix.Length..]) : null;

    private static int FetchNumber(string? fetchState)
    {
        try
        {
            return fetchState is not null && JsonNode.Parse(fetchState) is JsonObject state && state["fetch"] is JsonValue value
                && value.TryGetValue<int>(out var n) ? n : 0;
        }
        catch (System.Text.Json.JsonException)
        {
            return 0;
        }
    }
}

/// <summary>
/// The store row of a <c>fullfeed</c> feed: an optional title (returned by fetches and resolutions), whether a fetch is
/// <see cref="Complete"/> (default <c>true</c>) and the entries in the order a fetch returns them.
/// </summary>
public sealed record FullFeed(string? Title = null, bool Complete = true, IReadOnlyList<FullFeedEntry>? Entries = null)
{
    public IReadOnlyList<FullFeedEntry> Entries { get; init; } = Entries ?? [];
}

/// <summary>An entry of a <c>fullfeed</c> feed; <see cref="EntryId"/> is 1 to 32 characters of <c>[a-z0-9-]</c>.</summary>
public sealed record FullFeedEntry(string EntryId, string Title, DateTimeOffset PublishedAt, string? ThumbnailUrl = null)
{
    public static bool IsValidEntryId(string? id) =>
        id is { Length: >= 1 and <= 32 } && id.All(c => char.IsAsciiLetterLower(c) || char.IsAsciiDigit(c) || c == '-');
}

/// <summary>The last fetch context <c>fullfeed</c> saw (<c>last:fullfeed-fetch</c>).</summary>
public sealed record FullFeedFetchSeen(string ExternalId, string? FetchState, DateTimeOffset? LastFetchedAt);
