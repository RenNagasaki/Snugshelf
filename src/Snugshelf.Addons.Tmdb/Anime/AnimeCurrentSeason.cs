using Microsoft.Extensions.Logging;
using Snugshelf.Addons.Abstractions;
using Snugshelf.Addons.Abstractions.Catalogue;
using Snugshelf.Addons.Abstractions.Providers;

namespace Snugshelf.Addons.Tmdb;

/// <summary>
/// The current season of AniList by popularity (D155 (j)), each entry matched to TMDB through the stored mapping, else by a TMDB
/// search for its English or romaji title with the exact start year (format <c>MOVIE</c> as a movie; <c>TV</c>, <c>TV_SHORT</c> and
/// <c>ONA</c> as a series; other formats only through the mapping). Unmatched entries are dropped, duplicates merged by (kind,
/// TMDB id) in AniList order. A list is kept for <see cref="KeepFor"/>, one resolved without a mapping for
/// <see cref="KeepWithoutMappingFor"/>, a failure never.
/// </summary>
internal sealed partial class AnimeCurrentSeason(
    AniListClient anilist, TmdbClient client, AnimeMappingStore mapping, AddonContext context, ILogger<AnimeCurrentSeason> logger)
    : IAnimeCurrentSeason, IAsyncDisposable
{
    public static readonly TimeSpan KeepFor = TimeSpan.FromHours(6);

    public static readonly TimeSpan KeepWithoutMappingFor = TimeSpan.FromMinutes(10);

    public static readonly TimeSpan LoadLimit = TimeSpan.FromMinutes(3);

    private const int AtOnce = 4;

    private const string Stopping = "The addon is stopping.";

    private sealed record ListKey(AnimeSeason Season, string Language);

    private sealed record Kept(IReadOnlyList<TmdbDiscoverItem> Items, DateTimeOffset Until);

    /// <summary>How a load ended: with items or with the text of its failure.</summary>
    private sealed record Loaded(IReadOnlyList<TmdbDiscoverItem>? Items, string? Failure);

    private readonly TimeProvider _time = context.TimeProvider;
    private readonly Lock _gate = new();
    private readonly Dictionary<ListKey, Kept> _kept = [];
    private readonly Dictionary<ListKey, Task<Loaded>> _running = [];
    private readonly CancellationTokenSource _stop = new();
    private bool _disposed;

    public async Task<IReadOnlyList<TmdbDiscoverItem>> GetAsync(string contentKind, string language, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var now = _time.GetUtcNow();
        var key = new ListKey(AnimeSeasons.Current(DateOnly.FromDateTime(now.UtcDateTime)), language);
        Task<Loaded>? load;
        lock (_gate)
        {
            if (_disposed)
                throw new ProviderUnavailableException(Stopping);
            if (_kept.TryGetValue(key, out var kept) && kept.Until > now)
                return OfKind(kept.Items, contentKind);
            if (!_running.TryGetValue(key, out load))
            {
                load = Task.Run(() => RunAsync(key), CancellationToken.None);
                _running[key] = load;
            }
        }
        var loaded = await load.WaitAsync(cancellationToken).ConfigureAwait(false);
        return OfKind(loaded.Items ?? throw new ProviderUnavailableException(loaded.Failure!), contentKind);
    }

    /// <summary>Ends the running loads and waits for them: one that runs on would keep the load context of the addon alive.</summary>
    public async ValueTask DisposeAsync()
    {
        List<Task<Loaded>> running;
        lock (_gate)
        {
            if (_disposed)
                return;
            _disposed = true;
            running = [.. _running.Values];
        }
        await _stop.CancelAsync().ConfigureAwait(false);
        await Task.WhenAll(running).ConfigureAwait(false);
        _stop.Dispose();
    }

    /// <summary>Never throws, so a load nobody waits for any more leaves no unobserved exception.</summary>
    private async Task<Loaded> RunAsync(ListKey key)
    {
        var (loaded, keepFor) = await LoadAsync(key).ConfigureAwait(false);
        if (loaded.Failure is { } failure && !_stop.IsCancellationRequested)
            LogFailed(logger, failure);
        lock (_gate)
        {
            _running.Remove(key);
            if (loaded.Items is { } items)
                Keep(key, items, keepFor);
        }
        return loaded;
    }

    private async Task<(Loaded Loaded, TimeSpan KeepFor)> LoadAsync(ListKey key)
    {
        using var limit = new CancellationTokenSource(LoadLimit, _time);
        using var either = CancellationTokenSource.CreateLinkedTokenSource(_stop.Token, limit.Token);
        try
        {
            var entries = await anilist.SeasonAsync(key.Season, either.Token).ConfigureAwait(false);
            var map = await mapping.GetAsync(either.Token).ConfigureAwait(false);
            var items = await ResolveAsync(entries, map, key.Language, either.Token).ConfigureAwait(false);
            return (new Loaded(items, null), map.Count > 0 ? KeepFor : KeepWithoutMappingFor);
        }
        catch (ProviderUnavailableException e)
        {
            return Failed(e.Message);
        }
        catch (OperationCanceledException) when (either.IsCancellationRequested)
        {
            return Failed(_stop.IsCancellationRequested ? Stopping : "The current season did not load in time.");
        }
#pragma warning disable CA1031 // Every failed load is an outage for the requests that wait; the next one loads again.
        catch (Exception e)
#pragma warning restore CA1031
        {
            // Without the message: only the failures handled above are sure to name no address.
            LogUnexpected(logger, e.GetType().FullName, e.StackTrace);
            return Failed("The current season could not be loaded.");
        }
    }

    private static (Loaded Loaded, TimeSpan KeepFor) Failed(string failure) => (new Loaded(null, failure), TimeSpan.Zero);

    private void Keep(ListKey key, IReadOnlyList<TmdbDiscoverItem> items, TimeSpan duration)
    {
        var now = _time.GetUtcNow();
        foreach (var (stale, _) in _kept.Where(k => k.Value.Until <= now).ToList())
            _kept.Remove(stale);
        _kept[key] = new Kept(items, now + duration);
    }

    private async Task<IReadOnlyList<TmdbDiscoverItem>> ResolveAsync(
        IReadOnlyList<AniListEntry> entries, IReadOnlyDictionary<int, AnimeTmdbId> map, string language, CancellationToken cancellationToken)
    {
        var resolved = new TmdbDiscoverItem?[entries.Count];
        await Parallel.ForEachAsync(Enumerable.Range(0, entries.Count),
            new ParallelOptions { MaxDegreeOfParallelism = AtOnce, CancellationToken = cancellationToken },
            async (index, token) => resolved[index] = await ResolveAsync(entries[index], map, language, token).ConfigureAwait(false)).ConfigureAwait(false);
        return [.. resolved.OfType<TmdbDiscoverItem>().DistinctBy(i => (i.ContentKind, i.TmdbId))];
    }

    private async Task<TmdbDiscoverItem?> ResolveAsync(
        AniListEntry entry, IReadOnlyDictionary<int, AnimeTmdbId> map, string language, CancellationToken cancellationToken)
    {
        if (map.TryGetValue(entry.Id, out var mapped))
        {
            var kind = mapped.ContentKind ?? KindOf(entry.Format) ?? CatalogueContentKinds.Series;
            return await client.GetDiscoverItemAsync(kind, mapped.TmdbId, language, cancellationToken).ConfigureAwait(false);
        }
        if (KindOf(entry.Format) is not { } searchKind || entry.Year is not { } year)
            return null;
        foreach (var title in new[] { entry.English, entry.Romaji }.OfType<string>().Distinct(StringComparer.Ordinal))
        {
            if (await client.SearchExactAsync(searchKind, title, year, language, cancellationToken).ConfigureAwait(false) is { } hit)
                return hit;
        }
        return null;
    }

    private static string? KindOf(string? format) => format switch
    {
        "MOVIE" => CatalogueContentKinds.Movie,
        "TV" or "TV_SHORT" or "ONA" => CatalogueContentKinds.Series,
        _ => null,
    };

    private static List<TmdbDiscoverItem> OfKind(IReadOnlyList<TmdbDiscoverItem> items, string contentKind) =>
        [.. items.Where(i => i.ContentKind == contentKind)];

    [LoggerMessage(Level = LogLevel.Warning, Message = "The current anime season could not be loaded: {Failure}")]
    private static partial void LogFailed(ILogger logger, string failure);

    [LoggerMessage(Level = LogLevel.Error, Message = "The load of the current anime season failed with {ExceptionType} {StackTrace}")]
    private static partial void LogUnexpected(ILogger logger, string? exceptionType, string? stackTrace);
}
