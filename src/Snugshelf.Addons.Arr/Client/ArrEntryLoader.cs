namespace Snugshelf.Addons.Arr;

internal enum ArrEntryKind
{
    Movie,
    Series,
    Season,
    Episode,
}

/// <summary>State of one instance in a snapshot. <see cref="KeyUnreadable"/> behaves like <see cref="Unreachable"/>.</summary>
internal enum ArrInstanceState
{
    Ok,
    Unreachable,
    KeyUnreadable,
}

/// <summary>
/// A file as *arr reports it: <see cref="Path"/> as *arr sees it, <see cref="LocalPath"/> through the mappings of the instance
/// (<c>null</c> when it cannot be placed). <see cref="OwnerId"/> is the movie or series.
/// </summary>
internal sealed record ArrFile(int Id, int OwnerId, string? Path, string? LocalPath, long Size, int? SeasonNumber);

/// <summary>A movie or series with its external ids; missing ids (0 or empty) are <c>null</c>.</summary>
internal sealed record ArrEntryIds(
    ArrEntryKind Kind, int Id, bool Monitored, int? TmdbId, int? TvdbId, string? ImdbId, string? Path = null, string? LocalPath = null)
{
    public static ArrEntryIds Of(ArrMovie movie, string? localPath) =>
        new(ArrEntryKind.Movie, movie.Id, movie.Monitored, Positive(movie.TmdbId), null, Text(movie.ImdbId), movie.Path, localPath);

    public static ArrEntryIds Of(ArrSeries series, string? localPath) =>
        new(ArrEntryKind.Series, series.Id, series.Monitored, Positive(series.TmdbId), Positive(series.TvdbId), Text(series.ImdbId), series.Path, localPath);

    private static int? Positive(int? value) => value > 0 ? value : null;

    private static string? Text(string? value) => string.IsNullOrWhiteSpace(value) ? null : value;
}

/// <summary>
/// What one bulk call of an instance returned (D145). <see cref="State"/> is not <c>Ok</c> when the key cannot be read or the
/// instance did not answer with a usable list (<see cref="Code"/> tells why); then there are no entries.
/// </summary>
internal sealed record ArrLoadedInstance(
    ArrInstanceConnection Instance, ArrInstanceState State, string? Code, IReadOnlyList<ArrEntryIds> Entries, IReadOnlyList<ArrFile> Files)
{
    public static ArrLoadedInstance Failed(ArrInstanceConnection instance, ArrInstanceState state, string code) => new(instance, state, code, [], []);
}

/// <summary>One bulk call of an instance as resources: movies of Radarr or series of Sonarr.</summary>
internal sealed record ArrBulkEntries(IReadOnlyList<ArrMovie> Movies, IReadOnlyList<ArrSeries> Series);

/// <summary>
/// Entries and files of one instance for ownership (D145): Radarr one <c>GET /api/v3/movie</c> with <c>movieFile.path</c>,
/// Sonarr one <c>GET /api/v3/series</c>, episode files only on demand per series. Every path goes through the instance's
/// mappings and is placed only when it lies under a given library folder; otherwise its <c>LocalPath</c> is <c>null</c>
/// ("unmapped"). The end of an <see cref="ArrBudget"/> around a call leaves as a cancellation, for the budget to turn into an outage.
/// </summary>
internal sealed class ArrEntryLoader(ArrApi api)
{
    public async Task<ArrLoadedInstance> LoadAsync(
        ArrInstanceConnection instance, IReadOnlyList<string> libraryFolders, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(instance);
        ArgumentNullException.ThrowIfNull(libraryFolders);
        if (instance.Connection is not { } connection)
            return ArrLoadedInstance.Failed(instance, ArrInstanceState.KeyUnreadable, ArrErrors.ApiKeyUnreadable);
        try
        {
            if (instance.Kind == ArrKind.Radarr)
            {
                var movies = await api.GetMoviesAsync(connection, cancellationToken).ConfigureAwait(false);
                var entries = movies.Select(m => ArrEntryIds.Of(m, Place(m.Path, instance, libraryFolders))).ToList();
                var files = movies.Where(m => m.MovieFile is { Id: > 0, Path.Length: > 0 })
                    .Select(m => ToFile(m.MovieFile!, m.Id, instance, libraryFolders)).ToList();
                return new ArrLoadedInstance(instance, ArrInstanceState.Ok, null, entries, files);
            }
            var series = await api.GetSeriesAsync(connection, cancellationToken).ConfigureAwait(false);
            return new ArrLoadedInstance(instance, ArrInstanceState.Ok, null,
                [.. series.Select(s => ArrEntryIds.Of(s, Place(s.Path, instance, libraryFolders)))], []);
        }
        catch (ArrApiException e)
        {
            return ArrLoadedInstance.Failed(instance, ArrInstanceState.Unreachable, e.Code);
        }
    }

    /// <summary>
    /// The same bulk call as resources (D146): Radarr movies with <c>hasFile</c>, Sonarr series with season statistics. Throws
    /// <see cref="ArrApiException"/>, also for an unreadable key.
    /// </summary>
    public async Task<ArrBulkEntries> LoadResourcesAsync(ArrInstanceConnection instance, CancellationToken cancellationToken)
    {
        var connection = Readable(instance);
        return instance.Kind == ArrKind.Radarr
            ? new ArrBulkEntries(await api.GetMoviesAsync(connection, cancellationToken).ConfigureAwait(false), [])
            : new ArrBulkEntries([], await api.GetSeriesAsync(connection, cancellationToken).ConfigureAwait(false));
    }

    /// <summary>Sonarr episode files of one series, placed like the entries. Throws <see cref="ArrApiException"/>.</summary>
    public async Task<IReadOnlyList<ArrFile>> LoadEpisodeFilesAsync(
        ArrInstanceConnection instance, int seriesId, IReadOnlyList<string> libraryFolders, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(libraryFolders);
        var files = await api.GetEpisodeFilesAsync(Readable(instance), seriesId, cancellationToken).ConfigureAwait(false);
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
            return [.. roots.Where(r => !string.IsNullOrEmpty(r.Path)).Select(r => ArrPathMapper.ToLocal(r.Path!, instance.Mappings)).OfType<string>()];
        }
        catch (ArrApiException)
        {
            return null;
        }
    }

    /// <summary>The mapped path when it lies under one of <paramref name="libraryFolders"/>, otherwise <c>null</c>.</summary>
    public static string? Place(string? foreignPath, ArrInstanceConnection instance, IReadOnlyList<string> libraryFolders)
    {
        ArgumentNullException.ThrowIfNull(instance);
        if (string.IsNullOrEmpty(foreignPath) || ArrPathMapper.ToLocal(foreignPath, instance.Mappings) is not { } local)
            return null;
        return ArrLibraryFolders.IsUnderAny(local, libraryFolders) ? local : null;
    }

    private static ArrConnection Readable(ArrInstanceConnection instance)
    {
        ArgumentNullException.ThrowIfNull(instance);
        return instance.Connection ?? throw new ArrApiException(ArrErrors.ApiKeyUnreadable, "The stored API key cannot be decrypted.");
    }

    private static ArrFile ToFile(ArrMediaFile file, int ownerId, ArrInstanceConnection instance, IReadOnlyList<string> libraryFolders) =>
        new(file.Id, ownerId, file.Path, Place(file.Path, instance, libraryFolders), file.Size, file.SeasonNumber);
}
