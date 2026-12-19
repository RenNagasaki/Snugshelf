using Snugshelf.Core.Cleanup;
using Snugshelf.Core.Entities;
using Snugshelf.Core.Integrations;

namespace Snugshelf.Cleanup.Actions.DeleteViaArr;

/// <summary>
/// Unmonitor nach DELETION_RULES „Zusätzlich für <c>DeleteViaArr</c>“ Punkt 3, eine Stelle für den Schritt der Aktion und den
/// Prozessor offener Pflichten. Film: <c>monitored=false</c> per GET/PUT. Episode(n): <c>PUT episode/monitor</c>. Staffel:
/// Episoden und Staffel-Flag (PUT der Serie mit vollem <c>seasons</c>-Array). Serie: <c>monitored=false</c>.
/// Unbekannter Eintrag (<see cref="ArrCallStatus.NotFound"/>) zählt als erledigt: Was *arr nicht mehr kennt, lädt es nicht neu.
/// </summary>
public static class ArrUnmonitor
{
    public static async Task<ArrCallResult<bool>> RunAsync(IArrClient arr, Guid instanceId, ArrUnmonitorKind kind, ArrUnmonitorIds ids,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(arr);
        ArgumentNullException.ThrowIfNull(ids);
        var result = kind switch
        {
            ArrUnmonitorKind.Movie when ids.MovieId is { } movie => await arr.SetMovieMonitoredAsync(instanceId, movie, false, cancellationToken).ConfigureAwait(false),
            ArrUnmonitorKind.Episode when ids.EpisodeIds is { } episodes =>
                await arr.SetEpisodesMonitoredAsync(instanceId, episodes, false, cancellationToken).ConfigureAwait(false),
            ArrUnmonitorKind.Season when ids is { SeriesId: { } series, SeasonNumber: { } season } =>
                await SeasonAsync(arr, instanceId, series, season, ids.EpisodeIds ?? [], cancellationToken).ConfigureAwait(false),
            ArrUnmonitorKind.Series when ids.SeriesId is { } series =>
                await arr.SetSeriesMonitoredAsync(instanceId, series, false, cancellationToken).ConfigureAwait(false),
            _ => ArrCallResult<bool>.Fail(ArrCallStatus.BadResponse, CleanupErrors.ArrMismatch),
        };
        return IsEntryGone(result) ? ArrCallResult<bool>.Ok(true) : result;
    }

    /// <summary>Film, Serie oder Staffel unbekannt (<see cref="ArrCallResult{T}.IsEntryNotFound"/>), nicht die Instanz.</summary>
    public static bool IsEntryGone<T>(ArrCallResult<T> result)
    {
        ArgumentNullException.ThrowIfNull(result);
        return result.IsEntryNotFound;
    }

    private static async Task<ArrCallResult<bool>> SeasonAsync(IArrClient arr, Guid instanceId, int seriesId, int season, IReadOnlyList<int> episodes,
        CancellationToken cancellationToken)
    {
        var first = await arr.SetEpisodesMonitoredAsync(instanceId, episodes, false, cancellationToken).ConfigureAwait(false);
        if (!first.IsOk)
            return first;
        return await arr.SetSeasonMonitoredAsync(instanceId, seriesId, season, false, cancellationToken).ConfigureAwait(false);
    }
}
