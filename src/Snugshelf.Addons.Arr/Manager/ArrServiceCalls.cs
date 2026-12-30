using System.Text.Json.Nodes;

namespace Snugshelf.Addons.Arr;

/// <summary>The outcome of a call on one service; <see cref="Code"/> is a code of <see cref="ArrErrors"/>, <c>null</c> on success.</summary>
internal sealed record ArrCallResult<T>(T? Value, string? Code)
{
    public bool IsOk => Code is null;

    /// <summary>The instance answered but does not know the movie, series, season, episode or file.</summary>
    public bool IsEntryNotFound => Code == ArrErrors.EntryNotFound;
}

/// <summary>An episode of Sonarr; <see cref="EpisodeFileId"/> is <c>null</c> without a file (Sonarr sends <c>0</c>).</summary>
internal sealed record ArrEpisodeInfo(int Id, int SeasonNumber, int EpisodeNumber, int? EpisodeFileId, bool Monitored);

/// <summary>
/// The calls of the deletion rules on one service within one budget (D20). No call throws because of the instance. PUT bodies are
/// the resource as read with only <c>monitored</c> changed; deletes are file level only, the entry removals never delete files.
/// </summary>
internal sealed class ArrServiceCalls(ArrApi api, ArrOpenedService service, ArrBudgetScope scope)
{
    /// <summary>Radarr <c>GET /api/v3/moviefile?movieId=</c>, paths mapped without a library restriction.</summary>
    public Task<ArrCallResult<IReadOnlyList<ArrFile>>> GetMovieFilesAsync(int movieId) =>
        CallAsync<IReadOnlyList<ArrFile>>(ArrKind.Radarr, async (connection, token) =>
        {
            var files = await api.GetMovieFilesAsync(connection, movieId, token).ConfigureAwait(false);
            return [.. files.Select(f => ToFile(f, f.MovieId ?? movieId))];
        });

    /// <summary>Sonarr <c>GET /api/v3/episodefile?seriesId=</c>, paths mapped without a library restriction.</summary>
    public Task<ArrCallResult<IReadOnlyList<ArrFile>>> GetEpisodeFilesAsync(int seriesId) =>
        CallAsync<IReadOnlyList<ArrFile>>(ArrKind.Sonarr, async (connection, token) =>
        {
            var files = await api.GetEpisodeFilesAsync(connection, seriesId, token).ConfigureAwait(false);
            return [.. files.Select(f => ToFile(f, f.SeriesId ?? seriesId))];
        });

    public Task<ArrCallResult<IReadOnlyList<ArrEpisodeInfo>>> GetEpisodesAsync(int seriesId) =>
        CallAsync<IReadOnlyList<ArrEpisodeInfo>>(ArrKind.Sonarr, async (connection, token) =>
        {
            var episodes = await api.GetEpisodesAsync(connection, seriesId, token).ConfigureAwait(false);
            return [.. episodes.Select(e => new ArrEpisodeInfo(e.Id, e.SeasonNumber, e.EpisodeNumber, e.EpisodeFileId > 0 ? e.EpisodeFileId : null, e.Monitored))];
        });

    public Task<ArrCallResult<ArrMovie>> GetMovieAsync(int movieId) =>
        CallAsync(ArrKind.Radarr, (connection, token) => api.GetMovieAsync(connection, movieId, token));

    public Task<ArrCallResult<ArrSeries>> GetSeriesAsync(int seriesId) =>
        CallAsync(ArrKind.Sonarr, (connection, token) => api.GetSeriesAsync(connection, seriesId, token));

    public Task<ArrCallResult<bool>> DeleteMovieFileAsync(int movieFileId) =>
        WriteAsync(ArrKind.Radarr, (connection, token) => api.DeleteMovieFileAsync(connection, movieFileId, token));

    public Task<ArrCallResult<bool>> DeleteEpisodeFileAsync(int episodeFileId) =>
        WriteAsync(ArrKind.Sonarr, (connection, token) => api.DeleteEpisodeFileAsync(connection, episodeFileId, token));

    public Task<ArrCallResult<bool>> UnmonitorMovieAsync(int movieId) =>
        WriteAsync(ArrKind.Radarr, async (connection, token) =>
        {
            var movie = await api.GetMovieResourceAsync(connection, movieId, token).ConfigureAwait(false);
            movie["monitored"] = false;
            await api.PutMovieResourceAsync(connection, movieId, movie, token).ConfigureAwait(false);
        });

    /// <summary>An empty list sends nothing.</summary>
    public Task<ArrCallResult<bool>> UnmonitorEpisodesAsync(IReadOnlyList<int> episodeIds)
    {
        ArgumentNullException.ThrowIfNull(episodeIds);
        return WriteAsync(ArrKind.Sonarr, (connection, token) =>
            episodeIds.Count > 0 ? api.PutEpisodesMonitoredAsync(connection, episodeIds, false, token) : Task.CompletedTask);
    }

    /// <summary>The flag of one season in the series resource with every season; an unknown season is not found, without a PUT.</summary>
    public Task<ArrCallResult<bool>> UnmonitorSeasonAsync(int seriesId, int seasonNumber) =>
        WriteAsync(ArrKind.Sonarr, async (connection, token) =>
        {
            var series = await api.GetSeriesResourceAsync(connection, seriesId, token).ConfigureAwait(false);
            var season = (series["seasons"] as JsonArray)?.OfType<JsonObject>()
                .FirstOrDefault(s => s["seasonNumber"] is JsonValue v && v.TryGetValue<int>(out var n) && n == seasonNumber)
                ?? throw new ArrApiException(ArrErrors.EntryNotFound, $"Series {seriesId} has no season {seasonNumber}.");
            season["monitored"] = false;
            await api.PutSeriesResourceAsync(connection, seriesId, series, token).ConfigureAwait(false);
        });

    public Task<ArrCallResult<bool>> UnmonitorSeriesAsync(int seriesId) =>
        WriteAsync(ArrKind.Sonarr, async (connection, token) =>
        {
            var series = await api.GetSeriesResourceAsync(connection, seriesId, token).ConfigureAwait(false);
            series["monitored"] = false;
            await api.PutSeriesResourceAsync(connection, seriesId, series, token).ConfigureAwait(false);
        });

    public Task<ArrCallResult<bool>> RemoveMovieAsync(int movieId) =>
        WriteAsync(ArrKind.Radarr, (connection, token) => api.RemoveMovieAsync(connection, movieId, token));

    public Task<ArrCallResult<bool>> RemoveSeriesAsync(int seriesId) =>
        WriteAsync(ArrKind.Sonarr, (connection, token) => api.RemoveSeriesAsync(connection, seriesId, token));

    private Task<ArrCallResult<bool>> WriteAsync(ArrKind kind, Func<ArrConnection, CancellationToken, Task> call) =>
        CallAsync(kind, async (connection, token) =>
        {
            await call(connection, token).ConfigureAwait(false);
            return true;
        });

    private async Task<ArrCallResult<T>> CallAsync<T>(ArrKind kind, Func<ArrConnection, CancellationToken, Task<T>> call)
    {
        if (service.Instance.Kind != kind)
            return new ArrCallResult<T>(default, ArrErrors.KindMismatch);
        if (service.Instance.Connection is not { } connection)
            return new ArrCallResult<T>(default, service.Code ?? ArrErrors.ApiKeyUnreadable);
        try
        {
            return new ArrCallResult<T>(await scope.RunAsync(token => call(connection, token)).ConfigureAwait(false), null);
        }
        catch (ArrApiException e)
        {
            return new ArrCallResult<T>(default, e.HttpStatus == 404 ? ArrErrors.EntryNotFound : e.Code);
        }
    }

    private ArrFile ToFile(ArrMediaFile file, int ownerId) =>
        new(file.Id, ownerId, file.Path, string.IsNullOrEmpty(file.Path) ? null : ArrPathMapper.ToLocal(file.Path, service.Instance.Mappings), file.Size,
            file.SeasonNumber);
}
