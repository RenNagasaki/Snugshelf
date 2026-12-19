using Microsoft.Extensions.Logging;
using Snugshelf.Core.Entities;
using Snugshelf.Core.Integrations;
using Snugshelf.Core.Items.Kinds;
using Snugshelf.Core.Paths;

namespace Snugshelf.Integrations.Arr;

/// <summary>
/// <see cref="IArrDateAdded"/> per gebündeltem Abruf je Scan (Review GAP-7, nie je Datei):
/// Radarr: ein Aufruf <c>GET /api/v3/movie</c> (enthält <c>movieFile.dateAdded</c>).
/// Sonarr: <c>GET /api/v3/series</c>, dann <c>GET /api/v3/episodefile?seriesId=</c> nur je Serie mit Dateien
/// (<c>statistics.episodeFileCount</c> &gt; 0), deren abgebildeter Pfad in einem Ordner einer Bibliothek der Instanz liegt
/// (ohne <c>seriesId</c> antwortet Sonarr 400). Schlüssel sind abgebildete Snugshelf-Pfade unter diesen Ordnern.
/// Ist die Instanz nicht erreichbar, kommt ein leeres Ergebnis mit Warnung: Der Scan läuft dann mit den übrigen Quellen (D19).
/// <para>
/// By kind (D145): the same bulk calls for every instance of the kind, restricted to the given library folders; per path
/// the earliest date any instance reports. An instance that does not answer contributes nothing.
/// </para>
/// </summary>
public sealed partial class ArrDateAdded(
    ArrInstanceConnections connections,
    ArrApi api,
    IPathMapper mapper,
    ILogger<ArrDateAdded> logger) : IArrDateAdded
{
    public async Task<IReadOnlyDictionary<string, DateTimeOffset>> GetByPathAsync(
        ContentKind content, IReadOnlyList<string> libraryFolders, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(libraryFolders);
        var result = new Dictionary<string, DateTimeOffset>(StringComparer.Ordinal);
        List<string> folders = [.. libraryFolders.Select(ArrPaths.NormalizeLocal).OfType<string>()];
        if (folders.Count == 0 || ArrKinds.ForContent(content) is not { } kind)
            return result;
        foreach (var instance in await connections.LoadAsync(kind, cancellationToken).ConfigureAwait(false))
            await AddAsync(result, instance, folders, cancellationToken).ConfigureAwait(false);
        return result;
    }

    /// <summary>Adds the dates of one instance, keeping the earlier date per path. Errors of the instance add nothing.</summary>
    private async Task AddAsync(
        Dictionary<string, DateTimeOffset> result, ArrInstanceConnection instance, IReadOnlyList<string> folders, CancellationToken cancellationToken)
    {
        var id = instance.Instance.Id;
        if (instance.Connection is not { } connection)
        {
            LogKeyUnreadable(logger, id);
            return;
        }

        List<ArrMediaFile> files;
        try
        {
            files = instance.Kind == ArrKind.Radarr
                ? await MovieFilesAsync(connection, cancellationToken).ConfigureAwait(false)
                : await EpisodeFilesAsync(connection, instance, folders, cancellationToken).ConfigureAwait(false);
        }
        catch (ArrApiException e)
        {
            LogUnavailable(logger, e, id, e.Code);
            return;
        }
        foreach (var file in files)
        {
            if (file.DateAdded is not { } added || string.IsNullOrEmpty(file.Path)
                || mapper.ToLocal(file.Path, instance.Mappings) is not { } local || !ArrLibraryFolders.IsUnderAny(local, folders))
                continue;
            result[local] = result.TryGetValue(local, out var known) && known < added ? known : added;
        }
    }

    private async Task<List<ArrMediaFile>> MovieFilesAsync(ArrConnection connection, CancellationToken cancellationToken)
    {
        var movies = await api.GetMoviesAsync(connection, cancellationToken).ConfigureAwait(false);
        return [.. movies.Where(m => m.MovieFile is not null).Select(m => m.MovieFile!)];
    }

    private async Task<List<ArrMediaFile>> EpisodeFilesAsync(
        ArrConnection connection, ArrInstanceConnection instance, IReadOnlyList<string> folders, CancellationToken cancellationToken)
    {
        var series = await api.GetSeriesAsync(connection, cancellationToken).ConfigureAwait(false);
        var files = new List<ArrMediaFile>();
        foreach (var show in series)
        {
            if (show.Statistics is { EpisodeFileCount: 0 } || string.IsNullOrEmpty(show.Path)
                || mapper.ToLocal(show.Path, instance.Mappings) is not { } local
                || !folders.Any(f => ArrPaths.IsUnder(local, f) || ArrPaths.IsUnder(f, local)))
                continue;
            files.AddRange(await api.GetEpisodeFilesAsync(connection, show.Id, cancellationToken).ConfigureAwait(false));
        }
        return files;
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "*arr instance {InstanceId}: API key cannot be decrypted, no dateAdded")]
    private static partial void LogKeyUnreadable(ILogger logger, Guid instanceId);

    [LoggerMessage(Level = LogLevel.Warning, Message = "*arr instance {InstanceId} unavailable ({Code}), no dateAdded for this scan")]
    private static partial void LogUnavailable(ILogger logger, Exception exception, Guid instanceId, string code);
}
