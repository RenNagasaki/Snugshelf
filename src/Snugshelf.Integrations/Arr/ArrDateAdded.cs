using Microsoft.Extensions.Logging;
using Snugshelf.Core.Entities;
using Snugshelf.Core.Integrations;
using Snugshelf.Core.Paths;

namespace Snugshelf.Integrations.Arr;

/// <summary>
/// <see cref="IArrDateAdded"/> per gebündeltem Abruf je Scan (Review GAP-7, nie je Datei):
/// Radarr: ein Aufruf <c>GET /api/v3/movie</c> (enthält <c>movieFile.dateAdded</c>).
/// Sonarr: <c>GET /api/v3/series</c>, dann <c>GET /api/v3/episodefile?seriesId=</c> nur je Serie mit Dateien
/// (<c>statistics.episodeFileCount</c> &gt; 0), deren abgebildeter Pfad in einem Ordner einer Bibliothek der Instanz liegt
/// (ohne <c>seriesId</c> antwortet Sonarr 400). Schlüssel sind abgebildete Snugshelf-Pfade unter diesen Ordnern.
/// Ist die Instanz nicht erreichbar, kommt ein leeres Ergebnis mit Warnung: Der Scan läuft dann mit den übrigen Quellen (D19).
/// </summary>
public sealed partial class ArrDateAdded(ArrInstanceService instances, ArrApi api, IPathMapper mapper, ILogger<ArrDateAdded> logger) : IArrDateAdded
{
    public async Task<IReadOnlyDictionary<string, DateTimeOffset>> GetByPathAsync(Guid arrInstanceId, CancellationToken cancellationToken)
    {
        var result = new Dictionary<string, DateTimeOffset>(StringComparer.Ordinal);
        var target = await instances.LoadTargetAsync(arrInstanceId, cancellationToken).ConfigureAwait(false);
        if (target is null || target.LibraryFolders.Count == 0)
            return result;
        if (target.Connection is not { } connection)
        {
            LogKeyUnreadable(logger, arrInstanceId);
            return result;
        }

        try
        {
            var files = target.Instance.Kind == ArrKind.Radarr
                ? await MovieFilesAsync(connection, cancellationToken).ConfigureAwait(false)
                : await EpisodeFilesAsync(connection, target, cancellationToken).ConfigureAwait(false);
            foreach (var file in files)
            {
                if (file.DateAdded is not { } added || string.IsNullOrEmpty(file.Path)
                    || mapper.ToLocal(file.Path, target.Mappings) is not { } local || !InLibrary(local, target))
                    continue;
                result[local] = result.TryGetValue(local, out var known) && known < added ? known : added;
            }
        }
        catch (ArrApiException e)
        {
            LogUnavailable(logger, e, arrInstanceId, e.Code);
            result.Clear();
        }
        return result;
    }

    private async Task<IEnumerable<ArrMediaFile>> MovieFilesAsync(ArrConnection connection, CancellationToken cancellationToken)
    {
        var movies = await api.GetMoviesAsync(connection, cancellationToken).ConfigureAwait(false);
        return movies.Where(m => m.MovieFile is not null).Select(m => m.MovieFile!);
    }

    private async Task<IEnumerable<ArrMediaFile>> EpisodeFilesAsync(ArrConnection connection, ArrTarget target, CancellationToken cancellationToken)
    {
        var series = await api.GetSeriesAsync(connection, cancellationToken).ConfigureAwait(false);
        var files = new List<ArrMediaFile>();
        foreach (var show in series)
        {
            if (show.Statistics is { EpisodeFileCount: 0 } || string.IsNullOrEmpty(show.Path)
                || mapper.ToLocal(show.Path, target.Mappings) is not { } local
                || !target.LibraryFolders.Any(f => ArrPaths.IsUnder(local, f.Path) || ArrPaths.IsUnder(f.Path, local)))
                continue;
            files.AddRange(await api.GetEpisodeFilesAsync(connection, show.Id, cancellationToken).ConfigureAwait(false));
        }
        return files;
    }

    private static bool InLibrary(string local, ArrTarget target) => target.LibraryFolders.Any(f => ArrPaths.IsUnder(local, f.Path));

    [LoggerMessage(Level = LogLevel.Warning, Message = "*arr instance {InstanceId}: API key cannot be decrypted, no dateAdded")]
    private static partial void LogKeyUnreadable(ILogger logger, Guid instanceId);

    [LoggerMessage(Level = LogLevel.Warning, Message = "*arr instance {InstanceId} unavailable ({Code}), no dateAdded for this scan")]
    private static partial void LogUnavailable(ILogger logger, Exception exception, Guid instanceId, string code);
}
