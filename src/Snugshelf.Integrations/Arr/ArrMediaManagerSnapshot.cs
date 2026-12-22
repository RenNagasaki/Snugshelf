using Snugshelf.Addons.Abstractions.Managers;

namespace Snugshelf.Integrations.Arr;

/// <summary>
/// An <see cref="IArrOwnershipSnapshot"/> as a contract snapshot: entry and file ids as decimal text
/// (<see cref="ArrKeys"/>). Season flags come from one <c>GetMonitoredAsync</c> per call, episode flags from
/// <c>GetEpisodesAsync</c> once per (service, series) for the snapshot's lifetime, as the <c>inArrMonitored</c> lookup
/// asks them (Re-Review R-M5). Not thread-safe: one caller at a time.
/// </summary>
public sealed class ArrMediaManagerSnapshot(IArrOwnershipSnapshot inner, IArrClient arr) : IOwnershipSnapshot
{
    private readonly Dictionary<(Guid Service, int Series), Dictionary<(int Season, int Episode), bool>?> episodes = [];

    public bool Complete => inner.Complete;

    public IReadOnlyList<ManagerServiceState> Services { get; } = [.. inner.Instances.Select(i => new ManagerServiceState(i.InstanceId,
        i.State == ArrInstanceState.Ok, i.State switch
        {
            ArrInstanceState.Ok => null,
            ArrInstanceState.KeyUnreadable => ArrErrors.ApiKeyUnreadable,
            _ => ArrErrors.Unreachable,
        }))];

    public async Task<IReadOnlyList<OwnershipResult>> ResolveAsync(IReadOnlyList<OwnershipQuery> queries, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(queries);
        var resolved = await inner.ResolveAsync([.. queries.Select(q => new ArrOwnershipQuery(q.LocalPath, q.ExternalIds))], cancellationToken)
            .ConfigureAwait(false);
        return [.. resolved.Select(ToResult)];
    }

    public static OwnershipResult ToResult(ArrOwnership ownership)
    {
        ArgumentNullException.ThrowIfNull(ownership);
        return ownership switch
        {
            { Status: ArrOwnershipStatus.Owned, InstanceId: { } instance, EntryId: { } entry } =>
                OwnershipResult.Owned(instance, ArrKeys.Format(entry), ownership.FileId is { } file ? ArrKeys.Format(file) : null),
            { Status: ArrOwnershipStatus.None } => OwnershipResult.None,
            { Status: ArrOwnershipStatus.Ambiguous } => OwnershipResult.Ambiguous,
            _ => OwnershipResult.Unknown,
        };
    }

    public bool? IsMonitored(Guid serviceId, string entryKey) =>
        ArrKeys.TryParse(entryKey, out var entry) ? inner.IsMonitored(serviceId, entry) : null;

    /// <summary>
    /// A season or episode the service answered for without listing it is not monitored; a series the service does not
    /// know has nothing monitored; a failed call leaves its references unknown.
    /// </summary>
    public async Task<ManagerCallResult<IReadOnlyList<ManagerMonitorState>>> GetMonitoredAsync(Guid serviceId, IReadOnlyList<ManagerMonitorRef> references,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(references);
        var seasonRefs = new HashSet<ArrEntryRef>();
        foreach (var reference in references)
        {
            if (reference.EpisodeNumber is null && ArrKeys.TryParse(reference.EntryKey, out var series))
                seasonRefs.Add(new ArrEntryRef(ArrEntryKind.Season, series, reference.SeasonNumber));
        }
        var seasonStates = new Dictionary<(int Series, int Season), bool?>();
        if (seasonRefs.Count > 0)
        {
            var answer = await arr.GetMonitoredAsync(serviceId, [.. seasonRefs], cancellationToken).ConfigureAwait(false);
            foreach (var entry in seasonRefs)
            {
                seasonStates[(entry.Id, entry.SeasonNumber!.Value)] = answer.IsOk
                    ? answer.Value!.FirstOrDefault(s => s.Entry.Id == entry.Id && s.Entry.SeasonNumber == entry.SeasonNumber)?.Monitored == true
                    : answer.Status == ArrCallStatus.NotFound ? false : null;
            }
        }

        var states = new List<ManagerMonitorState>(references.Count);
        foreach (var reference in references)
        {
            bool? monitored = null;
            if (ArrKeys.TryParse(reference.EntryKey, out var series))
            {
                if (reference.EpisodeNumber is not { } episode)
                    monitored = seasonStates.GetValueOrDefault((series, reference.SeasonNumber));
                else if (await EpisodesAsync(serviceId, series, cancellationToken).ConfigureAwait(false) is { } map)
                    monitored = map.GetValueOrDefault((reference.SeasonNumber, episode));
            }
            states.Add(new ManagerMonitorState(reference, monitored));
        }
        return ManagerCallResult<IReadOnlyList<ManagerMonitorState>>.Ok(states);
    }

    private async Task<Dictionary<(int Season, int Episode), bool>?> EpisodesAsync(Guid serviceId, int series, CancellationToken cancellationToken)
    {
        if (episodes.TryGetValue((serviceId, series), out var known))
            return known;
        var listed = await arr.GetEpisodesAsync(serviceId, series, cancellationToken).ConfigureAwait(false);
        Dictionary<(int, int), bool>? map = listed.IsOk
            ? listed.Value!.GroupBy(e => (e.SeasonNumber, e.EpisodeNumber)).ToDictionary(g => g.Key, g => g.Any(e => e.Monitored))
            : listed.Status == ArrCallStatus.NotFound ? [] : null;
        return episodes[(serviceId, series)] = map;
    }
}
