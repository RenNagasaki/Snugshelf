using System.Text.Json;
using System.Text.Json.Serialization;
using Snugshelf.Core.Cleanup;
using Snugshelf.Core.Entities;
using Snugshelf.Core.Integrations;

namespace Snugshelf.Cleanup.Actions.DeleteViaArr;

/// <summary>
/// *arr-IDs einer Unmonitor-Pflicht (<c>ArrUnmonitorPending.ArrIds</c>, Re-Review R-M4): immer der ganze Scope des Kandidaten,
/// nicht nur die schon gelöschten Dateien. <c>Movie</c>: <see cref="MovieId"/>. <c>Episode</c>: <see cref="SeriesId"/> und
/// <see cref="EpisodeIds"/>. <c>Season</c>: dazu <see cref="SeasonNumber"/> (Staffel-Flag). <c>Series</c>: <see cref="SeriesId"/>.
/// </summary>
public sealed record ArrUnmonitorIds(int? MovieId = null, int? SeriesId = null, int? SeasonNumber = null, IReadOnlyList<int>? EpisodeIds = null)
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    public string Write() => JsonSerializer.Serialize(this, Json);

    /// <summary>Liest <c>ArrIds</c>; unlesbares JSON → <c>null</c> (die Pflicht bleibt dann offen und zählt Fehlversuche).</summary>
    public static ArrUnmonitorIds? Read(string? json)
    {
        if (string.IsNullOrWhiteSpace(json))
            return null;
        try
        {
            return JsonSerializer.Deserialize<ArrUnmonitorIds>(json, Json);
        }
        catch (JsonException)
        {
            return null;
        }
    }
}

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

    /// <summary><c>ArrErrors.EntryNotFound</c> (Integrations): Film, Serie oder Staffel unbekannt, nicht die Instanz (<c>arr.not_found</c>).</summary>
    public const string EntryNotFound = "arr.entry_not_found";

    public static bool IsEntryGone<T>(ArrCallResult<T> result) =>
        result is { Status: ArrCallStatus.NotFound, Code: EntryNotFound };

    private static async Task<ArrCallResult<bool>> SeasonAsync(IArrClient arr, Guid instanceId, int seriesId, int season, IReadOnlyList<int> episodes,
        CancellationToken cancellationToken)
    {
        var first = await arr.SetEpisodesMonitoredAsync(instanceId, episodes, false, cancellationToken).ConfigureAwait(false);
        if (!first.IsOk)
            return first;
        return await arr.SetSeasonMonitoredAsync(instanceId, seriesId, season, false, cancellationToken).ConfigureAwait(false);
    }
}
