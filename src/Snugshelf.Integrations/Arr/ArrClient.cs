using System.Globalization;
using System.Text.Json.Nodes;
using Snugshelf.Core.Entities;
using Snugshelf.Core.Integrations;
using Snugshelf.Core.Paths;

namespace Snugshelf.Integrations.Arr;

/// <summary>
/// <see cref="IArrClient"/> über <see cref="ArrApi"/> (M4 Welle 0b). Lädt je Aufruf Instanz, Verbindung und Pfad-Mappings
/// (<see cref="ArrInstanceService.LoadTargetAsync"/>), bildet <see cref="ArrApiException"/> auf <see cref="ArrCallStatus"/> ab
/// und wirft selbst nie wegen der Instanz. Schreibend seit <c>m4-arr-delete</c>: PUT-Bodies sind das gelesene rohe Objekt mit nur
/// geändertem <c>monitored</c> (unbekannte Felder bleiben), <c>moveFiles=false</c>, Entfernen fest mit <c>deleteFiles=false</c> (D20). <see cref="GetEpisodesAsync"/> und
/// <see cref="ListEntriesAsync"/> (Welle 0b der Welle 1, Review B-3) geprüft 2026-11-25 gegen <c>openapi.json</c> (<c>develop</c>):
/// <c>EpisodeResource.episodeFileId</c> ist <c>int32</c> ohne <c>nullable</c> (0 = keine Datei), <c>SeriesResource</c>/<c>MovieResource</c>
/// tragen <c>monitored</c>, <c>tmdbId</c>, <c>tvdbId</c> (nur Sonarr) und <c>imdbId</c> (nullable).
/// </summary>
public sealed class ArrClient(ArrInstanceService instances, ArrApi api, IPathMapper mapper) : IArrClient
{
    private static readonly object Done = new();

    public Task<ArrCallResult<IReadOnlyList<ArrFile>>> GetMovieFilesAsync(Guid instanceId, int movieId, CancellationToken cancellationToken) =>
        CallAsync<IReadOnlyList<ArrFile>>(instanceId, ArrKind.Radarr, async target =>
        {
            var files = await api.GetMovieFilesAsync(target.Connection!, movieId, cancellationToken).ConfigureAwait(false);
            return files.Select(f => ToFile(f, f.MovieId ?? movieId, target)).ToList();
        }, cancellationToken);

    public Task<ArrCallResult<IReadOnlyList<ArrFile>>> GetEpisodeFilesAsync(Guid instanceId, int seriesId, CancellationToken cancellationToken) =>
        CallAsync<IReadOnlyList<ArrFile>>(instanceId, ArrKind.Sonarr, async target =>
        {
            var files = await api.GetEpisodeFilesAsync(target.Connection!, seriesId, cancellationToken).ConfigureAwait(false);
            return files.Select(f => ToFile(f, f.SeriesId ?? seriesId, target)).ToList();
        }, cancellationToken);

    public Task<ArrCallResult<IReadOnlyList<ArrMonitorState>>> GetMonitoredAsync(
        Guid instanceId, IReadOnlyList<ArrEntryRef> entries, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(entries);
        return CallAsync<IReadOnlyList<ArrMonitorState>>(instanceId, null, async target =>
        {
            var connection = target.Connection!;
            var result = new List<ArrMonitorState>(entries.Count);
            var movies = new Dictionary<int, ArrMovie?>();
            var series = new Dictionary<int, ArrSeries?>();
            var episodes = new Dictionary<int, Dictionary<int, ArrEpisode>?>();
            foreach (var entry in entries)
            {
                bool? monitored;
                switch (entry.Kind)
                {
                    case ArrEntryKind.Movie when target.Instance.Kind == ArrKind.Radarr:
                        if (!movies.TryGetValue(entry.Id, out var movie))
                            movies[entry.Id] = movie = await OrNullAsync(api.GetMovieAsync(connection, entry.Id, cancellationToken)).ConfigureAwait(false);
                        monitored = movie?.Monitored;
                        break;
                    case ArrEntryKind.Series or ArrEntryKind.Season when target.Instance.Kind == ArrKind.Sonarr:
                        if (!series.TryGetValue(entry.Id, out var show))
                            series[entry.Id] = show = await OrNullAsync(api.GetSeriesAsync(connection, entry.Id, cancellationToken)).ConfigureAwait(false);
                        monitored = entry.Kind == ArrEntryKind.Series
                            ? show?.Monitored
                            : show?.Seasons?.FirstOrDefault(s => s.SeasonNumber == entry.SeasonNumber)?.Monitored;
                        break;
                    case ArrEntryKind.Episode when target.Instance.Kind == ArrKind.Sonarr:
                        if (!episodes.TryGetValue(entry.Id, out var list))
                        {
                            var loaded = await OrNullAsync(api.GetEpisodesAsync(connection, entry.Id, cancellationToken)).ConfigureAwait(false);
                            episodes[entry.Id] = list = loaded?.ToDictionary(e => e.Id);
                        }
                        monitored = entry.EpisodeId is { } episodeId && list is not null && list.TryGetValue(episodeId, out var episode)
                            ? episode.Monitored
                            : null;
                        break;
                    default:
                        monitored = null;
                        break;
                }
                result.Add(new ArrMonitorState(entry, monitored));
            }
            return result;
        }, cancellationToken);
    }

    public Task<ArrCallResult<ArrEntry>> FindAsync(Guid instanceId, IReadOnlyDictionary<string, string> externalIds, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(externalIds);
        return CallAsync<ArrEntry>(instanceId, null, async target =>
        {
            var connection = target.Connection!;
            var imdb = externalIds.GetValueOrDefault("imdb");
            var tmdb = Number(externalIds.GetValueOrDefault("tmdb"));
            if (target.Instance.Kind == ArrKind.Radarr)
            {
                var movies = tmdb is { } t
                    ? await api.GetMoviesByTmdbAsync(connection, t, cancellationToken).ConfigureAwait(false)
                    : imdb is null ? [] : await api.GetMoviesAsync(connection, cancellationToken).ConfigureAwait(false);
                var movie = movies.FirstOrDefault(m => (tmdb is not null && m.TmdbId == tmdb)
                    || (imdb is not null && string.Equals(m.ImdbId, imdb, StringComparison.OrdinalIgnoreCase)));
                return movie is null ? null : new ArrEntry(ArrEntryKind.Movie, movie.Id, movie.Title, movie.Path, movie.Monitored);
            }

            var tvdb = Number(externalIds.GetValueOrDefault("tvdb"));
            var list = tvdb is { } v
                ? await api.GetSeriesByTvdbAsync(connection, v, cancellationToken).ConfigureAwait(false)
                : tmdb is null && imdb is null ? [] : await api.GetSeriesAsync(connection, cancellationToken).ConfigureAwait(false);
            var show = list.FirstOrDefault(s => (tvdb is not null && s.TvdbId == tvdb) || (tmdb is not null && s.TmdbId == tmdb)
                || (imdb is not null && string.Equals(s.ImdbId, imdb, StringComparison.OrdinalIgnoreCase)));
            return show is null ? null : new ArrEntry(ArrEntryKind.Series, show.Id, show.Title, show.Path, show.Monitored);
        }, cancellationToken);
    }

    public Task<ArrCallResult<IReadOnlyList<ArrEpisodeInfo>>> GetEpisodesAsync(Guid instanceId, int seriesId, CancellationToken cancellationToken) =>
        CallAsync<IReadOnlyList<ArrEpisodeInfo>>(instanceId, ArrKind.Sonarr, async target =>
        {
            var episodes = await api.GetEpisodesAsync(target.Connection!, seriesId, cancellationToken).ConfigureAwait(false);
            return episodes.Select(e => new ArrEpisodeInfo(e.Id, e.SeasonNumber, e.EpisodeNumber, e.EpisodeFileId > 0 ? e.EpisodeFileId : null, e.Monitored))
                .ToList();
        }, cancellationToken);

    public Task<ArrCallResult<IReadOnlyList<ArrEntryIds>>> ListEntriesAsync(Guid instanceId, CancellationToken cancellationToken) =>
        CallAsync<IReadOnlyList<ArrEntryIds>>(instanceId, null, async target =>
        {
            var connection = target.Connection!;
            if (target.Instance.Kind == ArrKind.Radarr)
            {
                var movies = await api.GetMoviesAsync(connection, cancellationToken).ConfigureAwait(false);
                return movies.Select(m => new ArrEntryIds(ArrEntryKind.Movie, m.Id, m.Monitored, Positive(m.TmdbId), null, Text(m.ImdbId))).ToList();
            }
            var series = await api.GetSeriesAsync(connection, cancellationToken).ConfigureAwait(false);
            return series.Select(s => new ArrEntryIds(ArrEntryKind.Series, s.Id, s.Monitored, Positive(s.TmdbId), Positive(s.TvdbId), Text(s.ImdbId)))
                .ToList();
        }, cancellationToken);

    public Task<ArrCallResult<bool>> DeleteMovieFileAsync(Guid instanceId, int movieFileId, CancellationToken cancellationToken) =>
        WriteAsync(instanceId, ArrKind.Radarr, target => api.DeleteMovieFileAsync(target.Connection!, movieFileId, cancellationToken), cancellationToken);

    public Task<ArrCallResult<bool>> DeleteEpisodeFileAsync(Guid instanceId, int episodeFileId, CancellationToken cancellationToken) =>
        WriteAsync(instanceId, ArrKind.Sonarr, target => api.DeleteEpisodeFileAsync(target.Connection!, episodeFileId, cancellationToken), cancellationToken);

    public Task<ArrCallResult<bool>> SetMovieMonitoredAsync(Guid instanceId, int movieId, bool monitored, CancellationToken cancellationToken) =>
        WriteAsync(instanceId, ArrKind.Radarr, async target =>
        {
            var movie = await api.GetMovieResourceAsync(target.Connection!, movieId, cancellationToken).ConfigureAwait(false);
            movie["monitored"] = monitored;
            await api.PutMovieResourceAsync(target.Connection!, movieId, movie, cancellationToken).ConfigureAwait(false);
        }, cancellationToken);

    public Task<ArrCallResult<bool>> SetEpisodesMonitoredAsync(Guid instanceId, IReadOnlyList<int> episodeIds, bool monitored, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(episodeIds);
        return WriteAsync(instanceId, ArrKind.Sonarr, async target =>
        {
            if (episodeIds.Count > 0)
                await api.PutEpisodesMonitoredAsync(target.Connection!, episodeIds, monitored, cancellationToken).ConfigureAwait(false);
        }, cancellationToken);
    }

    /// <summary>GET der Serie, Flag der einen Staffel ändern, PUT mit dem ganzen Objekt samt allen Staffeln. Unbekannte Staffel → <c>NotFound</c>.</summary>
    public Task<ArrCallResult<bool>> SetSeasonMonitoredAsync(Guid instanceId, int seriesId, int seasonNumber, bool monitored, CancellationToken cancellationToken) =>
        WriteAsync(instanceId, ArrKind.Sonarr, async target =>
        {
            var series = await api.GetSeriesResourceAsync(target.Connection!, seriesId, cancellationToken).ConfigureAwait(false);
            var season = (series["seasons"] as JsonArray)?.OfType<JsonObject>()
                .FirstOrDefault(s => s["seasonNumber"] is JsonValue v && v.TryGetValue<int>(out var n) && n == seasonNumber)
                ?? throw new ArrApiException(ArrErrors.EntryNotFound, $"Series {seriesId} has no season {seasonNumber}.") { HttpStatus = 404 };
            season["monitored"] = monitored;
            await api.PutSeriesResourceAsync(target.Connection!, seriesId, series, cancellationToken).ConfigureAwait(false);
        }, cancellationToken);

    public Task<ArrCallResult<bool>> SetSeriesMonitoredAsync(Guid instanceId, int seriesId, bool monitored, CancellationToken cancellationToken) =>
        WriteAsync(instanceId, ArrKind.Sonarr, async target =>
        {
            var series = await api.GetSeriesResourceAsync(target.Connection!, seriesId, cancellationToken).ConfigureAwait(false);
            series["monitored"] = monitored;
            await api.PutSeriesResourceAsync(target.Connection!, seriesId, series, cancellationToken).ConfigureAwait(false);
        }, cancellationToken);

    public Task<ArrCallResult<bool>> RemoveMovieAsync(Guid instanceId, int movieId, CancellationToken cancellationToken) =>
        WriteAsync(instanceId, ArrKind.Radarr, target => api.RemoveMovieAsync(target.Connection!, movieId, cancellationToken), cancellationToken);

    public Task<ArrCallResult<bool>> RemoveSeriesAsync(Guid instanceId, int seriesId, CancellationToken cancellationToken) =>
        WriteAsync(instanceId, ArrKind.Sonarr, target => api.RemoveSeriesAsync(target.Connection!, seriesId, cancellationToken), cancellationToken);

    /// <summary>Schreibender Aufruf mit derselben Statusabbildung wie die lesenden; Erfolg = <c>Ok(true)</c>.</summary>
    private async Task<ArrCallResult<bool>> WriteAsync(Guid instanceId, ArrKind kind, Func<ArrTarget, Task> call, CancellationToken cancellationToken)
    {
        var result = await CallAsync<object>(instanceId, kind, async target =>
        {
            await call(target).ConfigureAwait(false);
            return Done;
        }, cancellationToken).ConfigureAwait(false);
        return result.IsOk ? ArrCallResult<bool>.Ok(true) : ArrCallResult<bool>.Fail(result.Status, result.Code!);
    }

    private ArrFile ToFile(ArrMediaFile file, int ownerId, ArrTarget target) =>
        new(file.Id, ownerId, file.Path, string.IsNullOrEmpty(file.Path) ? null : mapper.ToLocal(file.Path, target.Mappings), file.Size, file.SeasonNumber);

    private static int? Positive(int? value) => value > 0 ? value : null;

    private static string? Text(string? value) => string.IsNullOrWhiteSpace(value) ? null : value;

    private static int? Number(string? value) =>
        int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out var n) ? n : null;

    /// <summary>404 eines einzelnen Eintrags → <c>null</c>, alle übrigen Fehler bleiben Ausnahmen.</summary>
    private static async Task<T?> OrNullAsync<T>(Task<T> call)
        where T : class
    {
        try
        {
            return await call.ConfigureAwait(false);
        }
        catch (ArrApiException e) when (e.HttpStatus == 404)
        {
            return null;
        }
    }

    private async Task<ArrCallResult<T>> CallAsync<T>(Guid instanceId, ArrKind? kind, Func<ArrTarget, Task<T?>> call, CancellationToken cancellationToken)
        where T : class
    {
        var target = await instances.LoadTargetAsync(instanceId, cancellationToken).ConfigureAwait(false);
        if (target is null)
            return ArrCallResult<T>.Fail(ArrCallStatus.NotFound, ArrErrors.NotFound);
        if (kind is { } k && target.Instance.Kind != k)
            return ArrCallResult<T>.Fail(ArrCallStatus.BadResponse, ArrErrors.KindMismatch);
        if (target.Connection is null)
            return ArrCallResult<T>.Fail(ArrCallStatus.KeyUnreadable, ArrErrors.ApiKeyUnreadable);
        try
        {
            var value = await call(target).ConfigureAwait(false);
            return value is null ? ArrCallResult<T>.Fail(ArrCallStatus.NotFound, ArrErrors.EntryNotFound) : ArrCallResult<T>.Ok(value);
        }
        catch (ArrApiException e)
        {
            var status = e.HttpStatus == 404 ? ArrCallStatus.NotFound
                : e.Code == ArrErrors.Unreachable ? ArrCallStatus.Unreachable
                : e.Code == ArrErrors.Unauthorized ? ArrCallStatus.Unauthorized
                : ArrCallStatus.BadResponse;
            return ArrCallResult<T>.Fail(status, status == ArrCallStatus.NotFound ? ArrErrors.EntryNotFound : e.Code);
        }
    }
}
