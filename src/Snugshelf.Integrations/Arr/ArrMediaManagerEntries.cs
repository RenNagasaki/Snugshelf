using Snugshelf.Addons.Abstractions.Managers;
using Snugshelf.Addons.Abstractions.Services;
using Snugshelf.Core.Cleanup;

namespace Snugshelf.Integrations.Arr;

/// <summary>
/// The entry calls of <see cref="ArrMediaManager"/>, the *arr rules of DELETION_RULES "Additionally for
/// <c>DeleteViaArr</c>" 1, 3 and 4 (D20, R-M4): the files of an entry per scope with the unmonitor duty of the whole
/// scope, the unmonitor itself and the entry removal with <c>deleteFiles=false</c>. An entry *arr no longer knows counts
/// as unmonitored, a removal that answers 404 as removed.
/// </summary>
public static class ArrMediaManagerEntries
{
    /// <summary>The unmonitor level of a scope: the whole entry of Radarr is a movie, of Sonarr a series.</summary>
    public static ArrUnmonitorKind? UnmonitorKindOf(ArrKind kind, ManagerScope scope)
    {
        ArgumentNullException.ThrowIfNull(scope);
        return (kind, scope.Level) switch
        {
            (ArrKind.Radarr, ManagerScopeLevels.Entry) => ArrUnmonitorKind.Movie,
            (ArrKind.Sonarr, ManagerScopeLevels.Entry) => ArrUnmonitorKind.Series,
            (ArrKind.Sonarr, ManagerScopeLevels.Season) when scope.SeasonNumber is not null => ArrUnmonitorKind.Season,
            (ArrKind.Sonarr, ManagerScopeLevels.Episode) when scope is { SeasonNumber: not null, EpisodeNumber: not null } => ArrUnmonitorKind.Episode,
            _ => null,
        };
    }

    /// <summary>
    /// Radarr <c>moviefile?movieId=</c>; Sonarr <c>episodefile?seriesId=</c> plus <c>episode?seriesId=</c> below series
    /// level. A season keeps its files and episodes; an episode keeps the files of its episodes and unmonitors every
    /// episode sharing such a file (multi-episode files).
    /// </summary>
    public static async Task<ManagerCallResult<ManagerEntryFiles>> FilesAsync(IArrClient arr, ArrKind kind, Guid serviceId, string entryKey,
        ManagerScope scope, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(arr);
        if (!ArrKeys.TryParse(entryKey, out var entry) || UnmonitorKindOf(kind, scope) is not { } unmonitor)
            return ManagerCallResult<ManagerEntryFiles>.EntryNotFound(ArrCallCodes.EntryNotFound);

        IReadOnlyList<ArrFile> files;
        IReadOnlyList<ArrEpisodeInfo> episodes = [];
        if (kind == ArrKind.Radarr)
        {
            var movieFiles = await arr.GetMovieFilesAsync(serviceId, entry, cancellationToken).ConfigureAwait(false);
            if (!movieFiles.IsOk)
                return Failed<ManagerEntryFiles, IReadOnlyList<ArrFile>>(movieFiles);
            files = movieFiles.Value!;
        }
        else
        {
            var episodeFiles = await arr.GetEpisodeFilesAsync(serviceId, entry, cancellationToken).ConfigureAwait(false);
            if (!episodeFiles.IsOk)
                return Failed<ManagerEntryFiles, IReadOnlyList<ArrFile>>(episodeFiles);
            files = episodeFiles.Value!;
            if (unmonitor != ArrUnmonitorKind.Series)
            {
                var list = await arr.GetEpisodesAsync(serviceId, entry, cancellationToken).ConfigureAwait(false);
                if (!list.IsOk)
                    return Failed<ManagerEntryFiles, IReadOnlyList<ArrEpisodeInfo>>(list);
                episodes = list.Value!;
            }
        }

        ArrUnmonitorIds ids;
        switch (unmonitor)
        {
            case ArrUnmonitorKind.Movie:
                ids = new ArrUnmonitorIds(MovieId: entry);
                break;
            case ArrUnmonitorKind.Series:
                ids = new ArrUnmonitorIds(SeriesId: entry);
                break;
            case ArrUnmonitorKind.Season:
                files = [.. files.Where(f => f.SeasonNumber == scope.SeasonNumber)];
                ids = new ArrUnmonitorIds(SeriesId: entry, SeasonNumber: scope.SeasonNumber,
                    EpisodeIds: [.. episodes.Where(e => e.SeasonNumber == scope.SeasonNumber).Select(e => e.Id).Order()]);
                break;
            default:
                var own = episodes.Where(e => e.SeasonNumber == scope.SeasonNumber && e.EpisodeNumber == scope.EpisodeNumber).ToList();
                if (own.Count == 0)
                    return ManagerCallResult<ManagerEntryFiles>.EntryNotFound(ArrCallCodes.EntryNotFound);
                var fileIds = own.Select(e => e.EpisodeFileId).OfType<int>().ToHashSet();
                files = [.. files.Where(f => fileIds.Contains(f.Id))];
                ids = new ArrUnmonitorIds(SeriesId: entry,
                    EpisodeIds: [.. episodes.Where(e => own.Contains(e) || (e.EpisodeFileId is { } f && fileIds.Contains(f))).Select(e => e.Id).Order()]);
                break;
        }
        return ManagerCallResult<ManagerEntryFiles>.Ok(new ManagerEntryFiles(
            [.. files.Select(f => new ManagerFile(ArrKeys.Format(f.Id), f.LocalPath, f.Size, f.SeasonNumber))],
            new ManagerPendingAction(ArrActionKinds.Of(unmonitor), ids.Write())));
    }

    /// <summary>
    /// Movie: <c>monitored=false</c> by GET/PUT. Episodes: <c>PUT episode/monitor</c>. Season: its episodes, then the season
    /// flag. Series: <c>monitored=false</c>. Unreadable ids or an unknown action kind fail with <c>cleanup.arr_mismatch</c>.
    /// </summary>
    public static async Task<ManagerCallResult<bool>> UnmonitorAsync(IArrClient arr, Guid serviceId, string actionKind, string payloadJson,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(arr);
        var ids = ArrUnmonitorIds.Parse(payloadJson);
        if (ids is null || !ArrActionKinds.TryParse(actionKind, out var kind))
            return ManagerCallResult<bool>.Unavailable(CleanupErrors.ArrMismatch);
        var result = kind switch
        {
            ArrUnmonitorKind.Movie when ids.MovieId is { } movie => await arr.SetMovieMonitoredAsync(serviceId, movie, false, cancellationToken).ConfigureAwait(false),
            ArrUnmonitorKind.Episode when ids.EpisodeIds is { } episodes =>
                await arr.SetEpisodesMonitoredAsync(serviceId, episodes, false, cancellationToken).ConfigureAwait(false),
            ArrUnmonitorKind.Season when ids is { SeriesId: { } series, SeasonNumber: { } season } =>
                await SeasonAsync(arr, serviceId, series, season, ids.EpisodeIds ?? [], cancellationToken).ConfigureAwait(false),
            ArrUnmonitorKind.Series when ids.SeriesId is { } series =>
                await arr.SetSeriesMonitoredAsync(serviceId, series, false, cancellationToken).ConfigureAwait(false),
            _ => ArrCallResult<bool>.Fail(ArrCallStatus.BadResponse, CleanupErrors.ArrMismatch),
        };
        return result.IsEntryNotFound ? ManagerCallResult<bool>.Ok(true) : ToManager(result);
    }

    /// <summary>
    /// Only with <c>RemoveEntryAfterDelete</c> of the service and only while *arr reports no file of the entry (else the
    /// file would stay without an entry); always <c>deleteFiles=false</c> with the exclusion list. An entry that is
    /// already gone is kept, a <c>DELETE</c> that answers 404 counts as removed.
    /// </summary>
    public static async Task<ManagerCallResult<ManagerEntryRemoval>> RemoveEntryAsync(IArrClient arr, ArrKind kind, ServiceRecord service, string entryKey,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(arr);
        ArgumentNullException.ThrowIfNull(service);
        if (ArrServiceSettings.Parse(service.SettingsJson)?.RemoveEntryAfterDelete != true)
            return ManagerCallResult<ManagerEntryRemoval>.Ok(ManagerEntryRemoval.Kept);
        if (!ArrKeys.TryParse(entryKey, out var entryId))
            return ManagerCallResult<ManagerEntryRemoval>.EntryNotFound(ArrCallCodes.EntryNotFound);

        var instanceId = service.Id;
        var entryKind = kind == ArrKind.Radarr ? ArrEntryKind.Movie : ArrEntryKind.Series;
        var exists = await arr.GetMonitoredAsync(instanceId, [new ArrEntryRef(entryKind, entryId)], cancellationToken).ConfigureAwait(false);
        if (exists.IsEntryNotFound || (exists.IsOk && exists.Value!.All(s => s.Monitored is null)))
            return ManagerCallResult<ManagerEntryRemoval>.Ok(ManagerEntryRemoval.Kept);
        if (!exists.IsOk)
            return Failed<ManagerEntryRemoval, IReadOnlyList<ArrMonitorState>>(exists);
        var files = kind == ArrKind.Radarr
            ? await arr.GetMovieFilesAsync(instanceId, entryId, cancellationToken).ConfigureAwait(false)
            : await arr.GetEpisodeFilesAsync(instanceId, entryId, cancellationToken).ConfigureAwait(false);
        if (files.IsEntryNotFound)
            return ManagerCallResult<ManagerEntryRemoval>.Ok(ManagerEntryRemoval.Kept);
        if (!files.IsOk)
            return Failed<ManagerEntryRemoval, IReadOnlyList<ArrFile>>(files);
        if (files.Value!.Count > 0)
            return ManagerCallResult<ManagerEntryRemoval>.Ok(ManagerEntryRemoval.Kept);
        var result = kind == ArrKind.Radarr
            ? await arr.RemoveMovieAsync(instanceId, entryId, cancellationToken).ConfigureAwait(false)
            : await arr.RemoveSeriesAsync(instanceId, entryId, cancellationToken).ConfigureAwait(false);
        return result.IsOk || result.IsEntryNotFound
            ? ManagerCallResult<ManagerEntryRemoval>.Ok(ManagerEntryRemoval.Removed)
            : Failed<ManagerEntryRemoval, bool>(result);
    }

    /// <summary>An unknown entry is <see cref="ManagerCallStatus.EntryNotFound"/>, any other failure unavailable with the *arr code.</summary>
    public static ManagerCallResult<bool> ToManager(ArrCallResult<bool> result)
    {
        ArgumentNullException.ThrowIfNull(result);
        return result.IsOk ? ManagerCallResult<bool>.Ok(result.Value) : Failed<bool, bool>(result);
    }

    private static ManagerCallResult<TOut> Failed<TOut, TIn>(ArrCallResult<TIn> result) =>
        result.IsEntryNotFound
            ? ManagerCallResult<TOut>.EntryNotFound(result.Code)
            : ManagerCallResult<TOut>.Unavailable(result.Code ?? ArrErrors.BadResponse);

    private static async Task<ArrCallResult<bool>> SeasonAsync(IArrClient arr, Guid instanceId, int seriesId, int season, IReadOnlyList<int> episodes,
        CancellationToken cancellationToken)
    {
        var first = await arr.SetEpisodesMonitoredAsync(instanceId, episodes, false, cancellationToken).ConfigureAwait(false);
        if (!first.IsOk)
            return first;
        return await arr.SetSeasonMonitoredAsync(instanceId, seriesId, season, false, cancellationToken).ConfigureAwait(false);
    }
}
