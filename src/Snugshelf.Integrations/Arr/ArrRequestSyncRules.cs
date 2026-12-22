using Snugshelf.Core.Entities;
using Snugshelf.Core.Requests;

namespace Snugshelf.Integrations.Arr;

/// <summary>The pure *arr rules of the request sync (D146, REQUESTS "Sync"): entry completeness and queue downloads.</summary>
public static class ArrRequestSyncRules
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
                    return new RequestDownload(instanceId, ArrKeys.Format(g.Key), progress, eta);
                }),
        ];
    }
}
