using Microsoft.Extensions.Logging;
using Snugshelf.Addons.Abstractions.Managers;

namespace Snugshelf.Addons.Arr;

/// <summary>
/// Ownership of one kind from one bulk call per instance. Sonarr episode files are loaded at most once per series, and only for a
/// query without an exact file match whose candidates are at least two series; episode flags at most once per series. Every call
/// has its own budget and uses the connections of the load. Not thread-safe: one caller at a time.
/// </summary>
internal sealed partial class ArrOwnershipSnapshot : IOwnershipSnapshot
{
    private readonly ArrKind _kind;
    private readonly IReadOnlyList<string> _folders;
    private readonly ArrApi _api;
    private readonly ArrEntryLoader _loader;
    private readonly ArrBudget _budget;
    private readonly ILogger _logger;
    private readonly ArrOwnershipResolver _resolver;
    private readonly Dictionary<Guid, ArrOpenedService> _services;
    private readonly Dictionary<Guid, Dictionary<int, bool>> _monitored = [];
    private readonly HashSet<ArrOwnershipCandidate> _filesAsked = [];
    private readonly HashSet<ArrOwnershipCandidate> _filesFailed = [];
    private readonly Dictionary<(Guid Service, int Series), Dictionary<(int Season, int Episode), bool>?> _episodes = [];

    public ArrOwnershipSnapshot(ArrKind kind, IReadOnlyList<(ArrOpenedService Service, ArrLoadedInstance Loaded)> instances, IReadOnlyList<string> folders,
        ArrApi api, ArrEntryLoader loader, ArrBudget budget, ILogger logger)
    {
        ArgumentNullException.ThrowIfNull(instances);
        (_kind, _folders, _api, _loader, _budget, _logger) = (kind, folders, api, loader, budget, logger);
        _resolver = new ArrOwnershipResolver(instances.Select(i => new ArrOwnershipSource(i.Service.Id, i.Loaded.State, i.Loaded.Entries, i.Loaded.Files)));
        _services = instances.ToDictionary(i => i.Service.Id, i => i.Service);
        foreach (var (service, loaded) in instances.Where(i => i.Loaded.State == ArrInstanceState.Ok))
        {
            var flags = _monitored[service.Id] = [];
            foreach (var entry in loaded.Entries)
                flags[entry.Id] = entry.Monitored || flags.GetValueOrDefault(entry.Id);
        }
        Services = [.. instances.Select(i => new ManagerServiceState(i.Service.Id, i.Loaded.State == ArrInstanceState.Ok, i.Loaded.State switch
        {
            ArrInstanceState.Ok => null,
            ArrInstanceState.KeyUnreadable => ArrErrors.ApiKeyUnreadable,
            _ => ArrErrors.Unreachable,
        }))];
    }

    public bool Complete => _resolver.Complete;

    public IReadOnlyList<ManagerServiceState> Services { get; }

    public bool? IsMonitored(Guid serviceId, string entryKey) =>
        ArrKeys.TryParse(entryKey, out var entry) && _monitored.TryGetValue(serviceId, out var flags) && flags.TryGetValue(entry, out var flag) ? flag : null;

    public async Task<IReadOnlyList<OwnershipResult>> ResolveAsync(IReadOnlyList<OwnershipQuery> queries, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(queries);
        if (_kind == ArrKind.Sonarr)
            await LoadTieFilesAsync(queries, cancellationToken).ConfigureAwait(false);
        return [.. queries.Select(Resolve)];
    }

    /// <summary>
    /// A season or episode the service answered for without listing it is not monitored; a series the service does not know has
    /// nothing monitored. A failed call leaves its references unknown, the end of the time only those not reached.
    /// </summary>
    public async Task<ManagerCallResult<IReadOnlyList<ManagerMonitorState>>> GetMonitoredAsync(Guid serviceId, IReadOnlyList<ManagerMonitorRef> references,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(references);
        if (!_services.TryGetValue(serviceId, out var service))
            return ManagerCallResult<IReadOnlyList<ManagerMonitorState>>.Ok([.. references.Select(r => new ManagerMonitorState(r, null))]);

        using var scope = _budget.Start(ArrCallKind.Work, cancellationToken);
        var calls = new ArrServiceCalls(_api, service, scope);
        var seasons = await SeasonsAsync(calls, scope, references).ConfigureAwait(false);
        var states = new List<ManagerMonitorState>(references.Count);
        foreach (var reference in references)
        {
            bool? monitored = null;
            if (ArrKeys.TryParse(reference.EntryKey, out var series))
            {
                if (reference.EpisodeNumber is not { } episode)
                    monitored = seasons.TryGetValue(series, out var flags) ? flags.Contains(reference.SeasonNumber) : null;
                else if (await EpisodesAsync(calls, scope, serviceId, series).ConfigureAwait(false) is { } map)
                    monitored = map.GetValueOrDefault((reference.SeasonNumber, episode));
            }
            states.Add(new ManagerMonitorState(reference, monitored));
        }
        return ManagerCallResult<IReadOnlyList<ManagerMonitorState>>.Ok(states);
    }

    /// <summary>The monitored seasons of each series a season reference names; a series that is not in it is unknown.</summary>
    private static async Task<Dictionary<int, HashSet<int>>> SeasonsAsync(ArrServiceCalls calls, ArrBudgetScope scope, IReadOnlyList<ManagerMonitorRef> references)
    {
        var monitored = new Dictionary<int, HashSet<int>>();
        foreach (var reference in references.Where(r => r.EpisodeNumber is null))
        {
            if (!ArrKeys.TryParse(reference.EntryKey, out var series) || monitored.ContainsKey(series))
                continue;
            var answer = await calls.GetSeriesAsync(series).ConfigureAwait(false);
            if (answer.IsOk)
                monitored[series] = [.. (answer.Value!.Seasons ?? []).Where(s => s.Monitored).Select(s => s.SeasonNumber)];
            else if (answer.IsEntryNotFound)
                monitored[series] = [];
            else
                return scope.Ended ? monitored : [];
        }
        return monitored;
    }

    private async Task<Dictionary<(int Season, int Episode), bool>?> EpisodesAsync(ArrServiceCalls calls, ArrBudgetScope scope, Guid serviceId, int series)
    {
        if (_episodes.TryGetValue((serviceId, series), out var known))
            return known;
        var listed = await calls.GetEpisodesAsync(series).ConfigureAwait(false);
        if (!listed.IsOk && scope.Ended)
            return null;
        Dictionary<(int, int), bool>? map = listed.IsOk
            ? listed.Value!.GroupBy(e => (e.SeasonNumber, e.EpisodeNumber)).ToDictionary(g => g.Key, g => g.Any(e => e.Monitored))
            : listed.IsEntryNotFound ? [] : null;
        return _episodes[(serviceId, series)] = map;
    }

    private async Task LoadTieFilesAsync(IReadOnlyList<OwnershipQuery> queries, CancellationToken cancellationToken)
    {
        var pending = new HashSet<ArrOwnershipCandidate>();
        foreach (var query in queries.Where(q => !_resolver.HasFileMatch(q.LocalPath)))
        {
            if (_resolver.Candidates(query.LocalPath) is { Count: > 1 } candidates)
                pending.UnionWith(candidates.Where(c => !_filesAsked.Contains(c)));
        }
        if (pending.Count == 0)
            return;

        using var scope = _budget.Start(ArrCallKind.Work, cancellationToken);
        var loaded = await Task.WhenAll(pending.GroupBy(c => c.InstanceId).OrderBy(g => g.Key)
            .Select(g => LoadFilesAsync(_services[g.Key].Instance, [.. g.OrderBy(c => c.EntryId)], scope))).ConfigureAwait(false);
        foreach (var (candidate, files) in loaded.SelectMany(l => l))
        {
            _filesAsked.Add(candidate);
            if (files is null)
                _filesFailed.Add(candidate);
            else
                _resolver.AddFiles(candidate.InstanceId, files);
        }
    }

    /// <summary>One result per candidate, <c>null</c> for files that could not be read, also after the end of the time.</summary>
    private async Task<List<(ArrOwnershipCandidate Candidate, IReadOnlyList<ArrFile>? Files)>> LoadFilesAsync(ArrInstanceConnection instance,
        IReadOnlyList<ArrOwnershipCandidate> candidates, ArrBudgetScope scope)
    {
        var result = new List<(ArrOwnershipCandidate, IReadOnlyList<ArrFile>?)>(candidates.Count);
        foreach (var candidate in candidates)
        {
            IReadOnlyList<ArrFile>? files = null;
            try
            {
                files = await scope.RunAsync(token => _loader.LoadEpisodeFilesAsync(instance, candidate.EntryId, _folders, token)).ConfigureAwait(false);
            }
            catch (ArrApiException e)
            {
                LogEpisodeFilesUnavailable(_logger, candidate.InstanceId, candidate.EntryId, e.Code);
            }
            result.Add((candidate, files));
        }
        return result;
    }

    // A tie whose episode files could not be read is not decidable now, so retryable Unknown, not Ambiguous.
    private OwnershipResult Resolve(OwnershipQuery query)
    {
        var result = _resolver.Resolve(query);
        return result.Status == OwnershipStatus.Ambiguous && !_resolver.HasFileMatch(query.LocalPath)
            && _resolver.Candidates(query.LocalPath).Any(_filesFailed.Contains)
            ? OwnershipResult.Unknown
            : result;
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "*arr instance {InstanceId}: episode files of series {SeriesId} unavailable ({Code})")]
    private static partial void LogEpisodeFilesUnavailable(ILogger logger, Guid instanceId, int seriesId, string code);
}
