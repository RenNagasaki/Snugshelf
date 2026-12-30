using Snugshelf.Addons.Abstractions.Managers;

namespace Snugshelf.Addons.Arr;

/// <summary>
/// The *arr rules of DELETION_RULES "Additionally for <c>DeleteViaArr</c>" 1, 3 and 4 (D20): the files of an entry per scope with
/// the unmonitor duty of the whole scope, the unmonitor itself and the entry removal. An entry *arr no longer knows counts as
/// unmonitored, a removal that answers 404 as removed.
/// </summary>
internal static class ArrMediaManagerEntries
{
    /// <summary>The code the deletion rules know for a duty that cannot be read (<c>CleanupErrors.ArrMismatch</c> of the host).</summary>
    public const string Mismatch = "cleanup.arr_mismatch";

    /// <summary>The unmonitor level of a scope, <c>null</c> for one the kind does not have.</summary>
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
    /// A season keeps its files and episodes; an episode keeps the files of its episodes and unmonitors every episode sharing
    /// such a file (multi-episode files). The episodes are read only below series level.
    /// </summary>
    public static async Task<ManagerCallResult<ManagerEntryFiles>> FilesAsync(ArrServiceCalls calls, int entry, ManagerScope scope, ArrUnmonitorKind unmonitor)
    {
        ArgumentNullException.ThrowIfNull(calls);
        ArgumentNullException.ThrowIfNull(scope);
        var listed = unmonitor == ArrUnmonitorKind.Movie
            ? await calls.GetMovieFilesAsync(entry).ConfigureAwait(false)
            : await calls.GetEpisodeFilesAsync(entry).ConfigureAwait(false);
        if (!listed.IsOk)
            return Failed<ManagerEntryFiles, IReadOnlyList<ArrFile>>(listed);
        var files = listed.Value!;
        IReadOnlyList<ArrEpisodeInfo> episodes = [];
        if (unmonitor is ArrUnmonitorKind.Season or ArrUnmonitorKind.Episode)
        {
            var list = await calls.GetEpisodesAsync(entry).ConfigureAwait(false);
            if (!list.IsOk)
                return Failed<ManagerEntryFiles, IReadOnlyList<ArrEpisodeInfo>>(list);
            episodes = list.Value!;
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
                    return ManagerCallResult<ManagerEntryFiles>.EntryNotFound(ArrErrors.EntryNotFound);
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

    /// <summary>The stored duty as its calls; <c>null</c> for an unknown action kind, unreadable JSON or ids that do not fit the kind.</summary>
    public static Func<ArrServiceCalls, Task<ArrCallResult<bool>>>? UnmonitorOf(string actionKind, string payloadJson)
    {
        if (ArrUnmonitorIds.Parse(payloadJson) is not { } ids || !ArrActionKinds.TryParse(actionKind, out var kind))
            return null;
        return (kind, ids) switch
        {
            (ArrUnmonitorKind.Movie, { MovieId: { } movie }) => calls => calls.UnmonitorMovieAsync(movie),
            (ArrUnmonitorKind.Episode, { EpisodeIds: { } episodes }) => calls => calls.UnmonitorEpisodesAsync(episodes),
            (ArrUnmonitorKind.Season, { SeriesId: { } series, SeasonNumber: { } season }) => calls => SeasonAsync(calls, series, season, ids.EpisodeIds ?? []),
            (ArrUnmonitorKind.Series, { SeriesId: { } series }) => calls => calls.UnmonitorSeriesAsync(series),
            _ => null,
        };
    }

    public static async Task<ManagerCallResult<bool>> UnmonitorAsync(ArrServiceCalls calls, Func<ArrServiceCalls, Task<ArrCallResult<bool>>> unmonitor)
    {
        ArgumentNullException.ThrowIfNull(unmonitor);
        var result = await unmonitor(calls).ConfigureAwait(false);
        return result.IsEntryNotFound ? ManagerCallResult<bool>.Ok(true) : ToManager(result);
    }

    /// <summary>
    /// Removes the entry only while *arr reports no file of it (else the file would stay without an entry). An entry that is
    /// already gone is kept, a <c>DELETE</c> that answers 404 counts as removed.
    /// </summary>
    public static async Task<ManagerCallResult<ManagerEntryRemoval>> RemoveEntryAsync(ArrServiceCalls calls, ArrKind kind, int entry)
    {
        ArgumentNullException.ThrowIfNull(calls);
        var failure = kind == ArrKind.Radarr
            ? (await calls.GetMovieAsync(entry).ConfigureAwait(false)).Code
            : (await calls.GetSeriesAsync(entry).ConfigureAwait(false)).Code;
        if (failure == ArrErrors.EntryNotFound)
            return ManagerCallResult<ManagerEntryRemoval>.Ok(ManagerEntryRemoval.Kept);
        if (failure is not null)
            return ManagerCallResult<ManagerEntryRemoval>.Unavailable(failure);
        var files = kind == ArrKind.Radarr
            ? await calls.GetMovieFilesAsync(entry).ConfigureAwait(false)
            : await calls.GetEpisodeFilesAsync(entry).ConfigureAwait(false);
        if (files.IsEntryNotFound || files.Value is { Count: > 0 })
            return ManagerCallResult<ManagerEntryRemoval>.Ok(ManagerEntryRemoval.Kept);
        if (!files.IsOk)
            return Failed<ManagerEntryRemoval, IReadOnlyList<ArrFile>>(files);
        var result = kind == ArrKind.Radarr
            ? await calls.RemoveMovieAsync(entry).ConfigureAwait(false)
            : await calls.RemoveSeriesAsync(entry).ConfigureAwait(false);
        return result.IsOk || result.IsEntryNotFound
            ? ManagerCallResult<ManagerEntryRemoval>.Ok(ManagerEntryRemoval.Removed)
            : Failed<ManagerEntryRemoval, bool>(result);
    }

    public static ManagerCallResult<bool> ToManager(ArrCallResult<bool> result)
    {
        ArgumentNullException.ThrowIfNull(result);
        return result.IsOk ? ManagerCallResult<bool>.Ok(result.Value) : Failed<bool, bool>(result);
    }

    private static ManagerCallResult<TOut> Failed<TOut, TIn>(ArrCallResult<TIn> result) =>
        result.IsEntryNotFound ? ManagerCallResult<TOut>.EntryNotFound(result.Code) : ManagerCallResult<TOut>.Unavailable(result.Code!);

    private static async Task<ArrCallResult<bool>> SeasonAsync(ArrServiceCalls calls, int seriesId, int season, IReadOnlyList<int> episodes)
    {
        var first = await calls.UnmonitorEpisodesAsync(episodes).ConfigureAwait(false);
        return first.IsOk ? await calls.UnmonitorSeasonAsync(seriesId, season).ConfigureAwait(false) : first;
    }
}
