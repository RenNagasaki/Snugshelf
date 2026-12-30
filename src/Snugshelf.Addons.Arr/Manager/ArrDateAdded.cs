using System.Collections.Concurrent;
using Microsoft.Extensions.Logging;
using Snugshelf.Addons.Abstractions.Services;

namespace Snugshelf.Addons.Arr;

/// <summary>
/// The added dates of a scan (D19, D145), in bulk and never per file: Radarr one <c>GET /api/v3/movie</c>, Sonarr
/// <c>GET /api/v3/series</c> and <c>GET /api/v3/episodefile?seriesId=</c> per series with files that touches a given folder, 4 at
/// once (without <c>seriesId</c> Sonarr answers 400). Per path the earliest date any instance reports.
/// <para>
/// An instance that fails contributes nothing and holds nothing back. One whose time ends contributes the series it finished; a
/// path in the folder of a series it did not finish stays without a date, and the next lookup for the same folders starts with
/// these series. That start is the only state kept between calls.
/// </para>
/// </summary>
internal sealed partial class ArrDateAdded(ArrServiceOpener opener, ArrApi api, ArrBudget budget, ILogger<ArrDateAdded> logger)
{
    public const int SeriesAtOnce = 4;

    private readonly ConcurrentDictionary<(Guid Service, string Folders), int> _nextSeries = new();

    public async Task<IReadOnlyDictionary<string, DateTimeOffset>> GetByPathAsync(IReadOnlyList<ServiceRecord> services, IReadOnlyList<string> libraryFolders,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(libraryFolders);
        List<string> folders = [.. libraryFolders.Select(LocalPaths.NormalizeLocal).OfType<string>()];
        if (folders.Count == 0 || services.Count == 0)
            return new Dictionary<string, DateTimeOffset>();
        using var scope = budget.Start(ArrCallKind.Dates, cancellationToken);
        var reports = await Task.WhenAll(services.OrderBy(s => s.Id).Select(s => ReportAsync(s, folders, scope, cancellationToken))).ConfigureAwait(false);

        var result = new Dictionary<string, DateTimeOffset>(StringComparer.Ordinal);
        foreach (var (path, added) in reports.SelectMany(r => r.Dates))
        {
            if (!reports.Any(r => r.MayStillReport(path)))
                KeepEarliest(result, path, added);
        }
        return result;
    }

    private static void KeepEarliest(Dictionary<string, DateTimeOffset> dates, string path, DateTimeOffset added) =>
        dates[path] = dates.TryGetValue(path, out var known) && known < added ? known : added;

    private async Task<Report> ReportAsync(ServiceRecord service, IReadOnlyList<string> folders, ArrBudgetScope scope, CancellationToken cancellationToken)
    {
        var opened = await opener.OpenAsync(service, scope, cancellationToken).ConfigureAwait(false);
        if (opened.Instance.Connection is not { } connection)
        {
            LogUnavailable(logger, null, service.Id, opened.Code!);
            return Report.Nothing;
        }
        try
        {
            if (opened.Instance.Kind == ArrKind.Radarr)
            {
                var movies = await scope.RunAsync(token => api.GetMoviesAsync(connection, token)).ConfigureAwait(false);
                return new Report(DatesOf(movies.Select(m => m.MovieFile).OfType<ArrMediaFile>(), opened.Instance, folders), []);
            }
            return await SeriesReportAsync(opened.Instance, connection, folders, scope, cancellationToken).ConfigureAwait(false);
        }
        catch (ArrApiException e)
        {
            LogUnavailable(logger, e, service.Id, e.Code);
            return Report.Nothing;
        }
    }

    private async Task<Report> SeriesReportAsync(ArrInstanceConnection instance, ArrConnection connection, IReadOnlyList<string> folders, ArrBudgetScope scope,
        CancellationToken cancellationToken)
    {
        var position = (instance.Id, string.Join('\0', folders.Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal)));
        var start = _nextSeries.GetValueOrDefault(position);
        var listed = await scope.RunAsync(token => api.GetSeriesAsync(connection, token)).ConfigureAwait(false);
        var series = new List<(int Id, string Folder)>();
        foreach (var show in listed.OrderBy(s => s.Id < start).ThenBy(s => s.Id))
        {
            if (show.Statistics is not { EpisodeFileCount: 0 } && !string.IsNullOrEmpty(show.Path)
                && ArrPathMapper.ToLocal(show.Path, instance.Mappings) is { } local
                && folders.Any(f => LocalPaths.IsUnder(local, f) || LocalPaths.IsUnder(f, local)))
                series.Add((show.Id, local));
        }

        var files = new List<ArrMediaFile>?[series.Count];
        var options = new ParallelOptions { MaxDegreeOfParallelism = SeriesAtOnce, CancellationToken = cancellationToken };
        await Parallel.ForEachAsync(Enumerable.Range(0, series.Count), options, async (index, failed) =>
        {
            try
            {
                files[index] = await scope.RunAsync(async token =>
                {
                    using var either = CancellationTokenSource.CreateLinkedTokenSource(token, failed);
                    return await api.GetEpisodeFilesAsync(connection, series[index].Id, either.Token).ConfigureAwait(false);
                }).ConfigureAwait(false);
            }
            catch (ArrApiException) when (scope.Ended)
            {
                // Not finished: the entry stays null.
            }
        }).ConfigureAwait(false);

        var dates = DatesOf(files.OfType<List<ArrMediaFile>>().SelectMany(f => f), instance, folders);
        var firstMissing = Array.IndexOf(files, null);
        if (firstMissing < 0)
        {
            _nextSeries.TryRemove(position, out _);
            return new Report(dates, []);
        }
        _nextSeries[position] = series[firstMissing].Id;
        LogTimeOver(logger, instance.Id, files.Count(f => f is not null), series.Count);
        return new Report(dates, series.Where((_, index) => files[index] is null).Select(s => s.Folder).ToHashSet(StringComparer.Ordinal));
    }

    private static Dictionary<string, DateTimeOffset> DatesOf(IEnumerable<ArrMediaFile> files, ArrInstanceConnection instance, IReadOnlyList<string> folders)
    {
        var dates = new Dictionary<string, DateTimeOffset>(StringComparer.Ordinal);
        foreach (var file in files)
        {
            if (file.DateAdded is { } added && ArrEntryLoader.Place(file.Path, instance, folders) is { } local)
                KeepEarliest(dates, local, added);
        }
        return dates;
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "*arr instance {InstanceId} unavailable ({Code}), no dateAdded for this scan")]
    private static partial void LogUnavailable(ILogger logger, Exception? exception, Guid instanceId, string code);

    [LoggerMessage(Level = LogLevel.Warning,
        Message = "*arr instance {InstanceId}: the time ended after {Finished} of {Total} series, the next lookup starts with the others")]
    private static partial void LogTimeOver(ILogger logger, Guid instanceId, int finished, int total);

    /// <summary>What one instance reported; <paramref name="Unfinished"/> are the mapped folders of the series it did not finish in time.</summary>
    private sealed record Report(Dictionary<string, DateTimeOffset> Dates, HashSet<string> Unfinished)
    {
        public static Report Nothing { get; } = new([], []);

        /// <summary>Whole folders are compared, so this is <see cref="LocalPaths.IsUnder"/> without a scan of every folder per file.</summary>
        public bool MayStillReport(string path)
        {
            if (Unfinished.Count == 0 || Dates.ContainsKey(path))
                return false;
            for (var folder = path; folder is not null; folder = LocalPaths.Parent(folder))
            {
                if (Unfinished.Contains(folder))
                    return true;
            }
            return false;
        }
    }
}
