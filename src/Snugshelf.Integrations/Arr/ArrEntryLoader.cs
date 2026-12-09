using Snugshelf.Core.Entities;
using Snugshelf.Core.Integrations;
using Snugshelf.Core.Paths;

namespace Snugshelf.Integrations.Arr;

/// <summary>
/// What one bulk call of an instance returned (D145). <see cref="State"/> is not <c>Ok</c> when the key cannot be decrypted
/// or the instance did not answer with a usable list (<see cref="Code"/> tells why); then there are no entries.
/// </summary>
public sealed record ArrLoadedInstance(
    ArrInstanceConnection Instance, ArrInstanceState State, string? Code, IReadOnlyList<ArrEntryIds> Entries, IReadOnlyList<ArrFile> Files)
{
    public ArrOwnershipSource Source => new(Instance.Instance.Id, State, Entries, Files);
}

/// <summary>
/// Entries and files of one instance for ownership (D145): Radarr one <c>GET /api/v3/movie</c> with <c>movieFile.path</c>,
/// Sonarr one <c>GET /api/v3/series</c>, episode files only on demand per series (<c>GET /api/v3/episodefile?seriesId=</c>).
/// Every path goes through the instance's mappings and is placed only when it lies under a given library folder;
/// otherwise its <c>LocalPath</c> is <c>null</c> ("unmapped").
/// </summary>
public sealed class ArrEntryLoader(ArrApi api, IPathMapper mapper)
{
    public async Task<ArrLoadedInstance> LoadAsync(
        ArrInstanceConnection instance, IReadOnlyList<string> libraryFolders, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(instance);
        ArgumentNullException.ThrowIfNull(libraryFolders);
        if (instance.Connection is not { } connection)
            return new ArrLoadedInstance(instance, ArrInstanceState.KeyUnreadable, ArrErrors.ApiKeyUnreadable, [], []);
        try
        {
            if (instance.Instance.Kind == ArrKind.Radarr)
            {
                var movies = await api.GetMoviesAsync(connection, cancellationToken).ConfigureAwait(false);
                var entries = movies.Select(m => ArrEntries.Movie(m, Place(m.Path, instance, libraryFolders))).ToList();
                var files = movies.Where(m => m.MovieFile is { Id: > 0, Path.Length: > 0 })
                    .Select(m => ToFile(m.MovieFile!, m.Id, instance, libraryFolders)).ToList();
                return new ArrLoadedInstance(instance, ArrInstanceState.Ok, null, entries, files);
            }
            var series = await api.GetSeriesAsync(connection, cancellationToken).ConfigureAwait(false);
            return new ArrLoadedInstance(instance, ArrInstanceState.Ok, null,
                [.. series.Select(s => ArrEntries.Series(s, Place(s.Path, instance, libraryFolders)))], []);
        }
        catch (ArrApiException e)
        {
            return new ArrLoadedInstance(instance, ArrInstanceState.Unreachable, e.Code, [], []);
        }
    }

    /// <summary>
    /// The same bulk call as resources (request sync, D146): Radarr movies with <c>hasFile</c>, Sonarr series with season
    /// statistics. Throws <see cref="ArrApiException"/>, also for an unreadable key.
    /// </summary>
    public async Task<ArrBulkEntries> LoadResourcesAsync(ArrInstanceConnection instance, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(instance);
        if (instance.Connection is not { } connection)
            throw new ArrApiException(ArrErrors.ApiKeyUnreadable, "The stored API key cannot be decrypted.");
        return instance.Instance.Kind == ArrKind.Radarr
            ? new ArrBulkEntries(await api.GetMoviesAsync(connection, cancellationToken).ConfigureAwait(false), [])
            : new ArrBulkEntries([], await api.GetSeriesAsync(connection, cancellationToken).ConfigureAwait(false));
    }

    /// <summary>Sonarr episode files of one series, placed like the entries. Throws <see cref="ArrApiException"/>.</summary>
    public async Task<IReadOnlyList<ArrFile>> LoadEpisodeFilesAsync(
        ArrInstanceConnection instance, int seriesId, IReadOnlyList<string> libraryFolders, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(instance);
        if (instance.Connection is not { } connection)
            throw new ArrApiException(ArrErrors.ApiKeyUnreadable, "The stored API key cannot be decrypted.");
        var files = await api.GetEpisodeFilesAsync(connection, seriesId, cancellationToken).ConfigureAwait(false);
        return [.. files.Where(f => !string.IsNullOrEmpty(f.Path)).Select(f => ToFile(f, f.SeriesId ?? seriesId, instance, libraryFolders))];
    }

    /// <summary>The mapped root folders of the instance (no library restriction); <c>null</c> when it cannot be asked.</summary>
    public async Task<IReadOnlyList<string>?> LoadRootFoldersAsync(ArrInstanceConnection instance, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(instance);
        if (instance.Connection is not { } connection)
            return null;
        try
        {
            var roots = await api.GetRootFoldersAsync(connection, cancellationToken).ConfigureAwait(false);
            return [.. roots.Where(r => !string.IsNullOrEmpty(r.Path)).Select(r => mapper.ToLocal(r.Path!, instance.Mappings)).OfType<string>()];
        }
        catch (ArrApiException)
        {
            return null;
        }
    }

    /// <summary>The mapped path when it lies under one of <paramref name="libraryFolders"/>, otherwise <c>null</c>.</summary>
    public string? Place(string? foreignPath, ArrInstanceConnection instance, IReadOnlyList<string> libraryFolders)
    {
        ArgumentNullException.ThrowIfNull(instance);
        if (string.IsNullOrEmpty(foreignPath) || mapper.ToLocal(foreignPath, instance.Mappings) is not { } local)
            return null;
        return ArrLibraryFolders.IsUnderAny(local, libraryFolders) ? local : null;
    }

    private ArrFile ToFile(ArrMediaFile file, int ownerId, ArrInstanceConnection instance, IReadOnlyList<string> libraryFolders) =>
        new(file.Id, ownerId, file.Path, Place(file.Path, instance, libraryFolders), file.Size, file.SeasonNumber);
}

/// <summary>One bulk call of an instance as resources: movies of Radarr or series of Sonarr.</summary>
public sealed record ArrBulkEntries(IReadOnlyList<ArrMovie> Movies, IReadOnlyList<ArrSeries> Series);

/// <summary>*arr resources as <see cref="ArrEntryIds"/>: external ids 0 or empty become <c>null</c>.</summary>
internal static class ArrEntries
{
    public static ArrEntryIds Movie(ArrMovie movie, string? localPath) =>
        new(ArrEntryKind.Movie, movie.Id, movie.Monitored, Positive(movie.TmdbId), null, Text(movie.ImdbId), movie.Path, localPath);

    public static ArrEntryIds Series(ArrSeries series, string? localPath) =>
        new(ArrEntryKind.Series, series.Id, series.Monitored, Positive(series.TmdbId), Positive(series.TvdbId), Text(series.ImdbId), series.Path, localPath);

    private static int? Positive(int? value) => value > 0 ? value : null;

    private static string? Text(string? value) => string.IsNullOrWhiteSpace(value) ? null : value;
}
