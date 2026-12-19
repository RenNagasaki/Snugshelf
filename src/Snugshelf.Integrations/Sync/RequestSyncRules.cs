using Snugshelf.Core.Entities;
using Snugshelf.Core.Integrations;
using Snugshelf.Core.Requests;
using Snugshelf.Integrations.Arr;

namespace Snugshelf.Integrations.Sync;

/// <summary>The pure rules of the request sync (D146, REQUESTS "Sync").</summary>
public static class RequestSyncRules
{
    /// <summary>
    /// *arr holds the requested content: a movie <c>hasFile</c>; a series has every requested season with
    /// <c>episodeCount &gt; 0</c> and <c>episodeFileCount &gt;= episodeCount</c>. A season without counted episodes is never
    /// complete, and a season *arr does not list is not complete either.
    /// </summary>
    public static bool ArrComplete(MediaRequest request, ArrMovie? movie, ArrSeries? series)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (request.Kind == DiscoverKind.Movie)
            return movie?.HasFile == true;
        if (series?.Seasons is not { } seasons || request.Seasons is not { Count: > 0 } requested)
            return false;
        return requested.All(number => seasons.FirstOrDefault(s => s.SeasonNumber == number)?.Statistics is { EpisodeCount: > 0 } statistics
            && statistics.EpisodeFileCount >= statistics.EpisodeCount);
    }

    /// <summary>
    /// The requested aired episodes of a show, season to episode numbers; <c>null</c> when a requested season has no aired
    /// episode, because such a season never counts as present.
    /// </summary>
    public static IReadOnlyDictionary<int, IReadOnlyCollection<int>>? AiredEpisodes(MediaRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        var result = new Dictionary<int, IReadOnlyCollection<int>>();
        foreach (var season in request.Seasons ?? [])
        {
            if (request.AiredEpisodes?.GetValueOrDefault(season) is not { Count: > 0 } episodes)
                return null;
            result[season] = episodes;
        }
        return result.Count == 0 ? null : result;
    }

    /// <summary>The title is present locally in the request quality: the movie, or every requested season of a show.</summary>
    public static bool LocallyPresent(MediaRequest request, TitlePresence presence)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(presence);
        if (request.Kind == DiscoverKind.Movie)
            return presence.Title == LocalPresence.Full;
        return request.Seasons is { Count: > 0 } seasons
            && seasons.All(s => presence.Seasons.GetValueOrDefault(s, LocalPresence.None) == LocalPresence.Full);
    }

    /// <summary>A sent show with a requested season without aired episodes gets new TMDB data at most once a day.</summary>
    public static bool NeedsAiredRefresh(MediaRequest request, DateTimeOffset now, TimeSpan interval)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (request.Kind != DiscoverKind.Show || request.Seasons is not { Count: > 0 } seasons)
            return false;
        if (seasons.All(s => request.AiredEpisodes?.GetValueOrDefault(s) is { Count: > 0 }))
            return false;
        return request.AiredEpisodesAt is not { } at || now - at >= interval;
    }

    /// <summary>
    /// Queue records per entry of <paramref name="entries"/>: progress from <c>size</c> and <c>sizeleft</c> over all records
    /// of the entry (a season pack is several), the latest <c>estimatedCompletionTime</c>.
    /// </summary>
    public static IReadOnlyList<RequestDownload> Downloads(Guid instanceId, ArrKind kind, IEnumerable<ArrQueueRecord> records, IReadOnlySet<int> entries)
    {
        ArgumentNullException.ThrowIfNull(records);
        ArgumentNullException.ThrowIfNull(entries);
        return
        [
            .. records
                .Select(r => (Entry: kind == ArrKind.Radarr ? r.MovieId : r.SeriesId, Record: r))
                .Where(r => r.Entry is { } id && entries.Contains(id))
                .GroupBy(r => r.Entry!.Value)
                .OrderBy(g => g.Key)
                .Select(g =>
                {
                    var size = g.Sum(r => Math.Max(0, r.Record.Size));
                    var left = g.Sum(r => Math.Clamp(r.Record.Sizeleft, 0, Math.Max(0, r.Record.Size)));
                    var progress = size > 0 ? Math.Round(1 - (left / size), 3) : 0;
                    var eta = g.Select(r => r.Record.EstimatedCompletionTime).Max();
                    return new RequestDownload(instanceId, g.Key, progress, eta);
                }),
        ];
    }
}
