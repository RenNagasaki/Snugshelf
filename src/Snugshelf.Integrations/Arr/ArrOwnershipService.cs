using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Snugshelf.Core.Entities;
using Snugshelf.Core.Integrations;
using Snugshelf.Core.Items.Kinds;
using Snugshelf.Core.Paths;
using Snugshelf.Data;

namespace Snugshelf.Integrations.Arr;

/// <summary>
/// <see cref="IArrOwnership"/> (D145): one bulk call per instance of the kind for each snapshot (<see cref="ArrEntryLoader"/>),
/// entries placed under the library folders of that kind, the rules in <see cref="ArrOwnershipResolver"/>. Coverage asks
/// <c>GET /api/v3/rootfolder</c> once per instance.
/// </summary>
public sealed partial class ArrOwnershipService(
    IDbContextFactory<SnugshelfDbContext> contexts,
    ArrInstanceConnections connections,
    ArrLibraryFolders libraries,
    ArrEntryLoader loader,
    ILogger<ArrOwnershipService> logger) : IArrOwnership
{
    public async Task<IArrOwnershipSnapshot> LoadAsync(ContentKind content, CancellationToken cancellationToken)
    {
        var kind = ArrKinds.Of(content);
        IReadOnlyList<ArrKindLibrary> all;
        await using (var db = await contexts.CreateDbContextAsync(cancellationToken).ConfigureAwait(false))
            all = await libraries.LoadAsync(db, cancellationToken).ConfigureAwait(false);
        var folders = ArrLibraryFolders.FoldersOf(all, kind);
        var loaded = new List<ArrLoadedInstance>();
        foreach (var instance in await connections.LoadAsync(kind, cancellationToken).ConfigureAwait(false))
        {
            var result = await loader.LoadAsync(instance, folders, cancellationToken).ConfigureAwait(false);
            if (result.State != ArrInstanceState.Ok)
                LogNotOk(logger, instance.Instance.Id, result.State, result.Code);
            loaded.Add(result);
        }
        return new Snapshot(content, kind, loaded, folders, loader, logger);
    }

    public async Task<IReadOnlyList<ArrLibraryCoverage>> GetLibraryCoverageAsync(CancellationToken cancellationToken)
    {
        IReadOnlyList<ArrKindLibrary> all;
        await using (var db = await contexts.CreateDbContextAsync(cancellationToken).ConfigureAwait(false))
            all = await libraries.LoadAsync(db, cancellationToken).ConfigureAwait(false);
        var kinds = all.Where(l => l.Kind is not null).Select(l => l.Kind!.Value).ToHashSet();
        var roots = new Dictionary<ArrKind, List<(Guid InstanceId, IReadOnlyList<string>? Roots)>>();
        foreach (var kind in kinds)
        {
            var list = roots[kind] = [];
            foreach (var instance in await connections.LoadAsync(kind, cancellationToken).ConfigureAwait(false))
                list.Add((instance.Instance.Id, await loader.LoadRootFoldersAsync(instance, cancellationToken).ConfigureAwait(false)));
        }

        return [.. all.Select(library =>
        {
            if (library.Kind is not { } kind)
                return new ArrLibraryCoverage(library.LibraryId, null, [], true);
            var instances = roots[kind];
            var covering = instances
                .Where(i => i.Roots is { } mapped && mapped.Any(root => library.Folders.Any(folder => Covers(root, folder))))
                .Select(i => i.InstanceId).ToList();
            return new ArrLibraryCoverage(library.LibraryId, ArrKinds.ContentOf(kind), covering, instances.All(i => i.Roots is not null));
        })];
    }

    private static bool Covers(string root, string folder) => ArrPaths.IsUnder(root, folder) || ArrPaths.IsUnder(folder, root);

    [LoggerMessage(Level = LogLevel.Warning, Message = "*arr instance {InstanceId} is {State} ({Code}), ownership snapshot incomplete")]
    private static partial void LogNotOk(ILogger logger, Guid instanceId, ArrInstanceState state, string? code);

    [LoggerMessage(Level = LogLevel.Warning, Message = "*arr instance {InstanceId}: episode files of series {SeriesId} unavailable ({Code})")]
    private static partial void LogEpisodeFilesUnavailable(ILogger logger, Guid instanceId, int seriesId, string code);

    /// <summary>
    /// One snapshot. Sonarr episode files are loaded at most once per (instance, series), and only for a query without an
    /// exact file match whose candidates are at least two series. Not thread-safe: one caller at a time.
    /// </summary>
    private sealed class Snapshot : IArrOwnershipSnapshot
    {
        private readonly ArrOwnershipResolver resolver;
        private readonly Dictionary<Guid, ArrLoadedInstance> byId;
        private readonly IReadOnlyList<string> folders;
        private readonly ArrEntryLoader loader;
        private readonly ILogger logger;
        private readonly HashSet<ArrOwnershipCandidate> filesLoaded = [];
        private readonly HashSet<ArrOwnershipCandidate> filesFailed = [];
        private readonly Dictionary<Guid, Dictionary<int, bool>> monitored = [];

        private readonly ArrKind kind;

        public Snapshot(ContentKind content, ArrKind kind, IReadOnlyList<ArrLoadedInstance> loaded, IReadOnlyList<string> folders, ArrEntryLoader loader,
            ILogger logger)
        {
            Content = content;
            this.kind = kind;
            resolver = new ArrOwnershipResolver(loaded.Select(l => l.Source));
            byId = loaded.ToDictionary(l => l.Instance.Instance.Id);
            Instances = [.. loaded.Select(l => new ArrOwnershipInstanceInfo(l.Instance.Instance.Id, l.Instance.Instance.Name, l.State))];
            this.folders = folders;
            this.loader = loader;
            this.logger = logger;
        }

        public ContentKind Content { get; }

        public bool Complete => resolver.Complete;

        public bool? IsMonitored(Guid instanceId, int entryId)
        {
            if (!byId.TryGetValue(instanceId, out var loaded) || loaded.State != ArrInstanceState.Ok)
                return null;
            if (!monitored.TryGetValue(instanceId, out var flags))
            {
                flags = [];
                foreach (var entry in loaded.Entries)
                    flags[entry.Id] = entry.Monitored || flags.GetValueOrDefault(entry.Id);
                monitored[instanceId] = flags;
            }
            return flags.TryGetValue(entryId, out var flag) ? flag : null;
        }

        public IReadOnlyList<ArrOwnershipInstanceInfo> Instances { get; }

        public async Task<IReadOnlyList<ArrOwnership>> ResolveAsync(IReadOnlyList<ArrOwnershipQuery> queries, CancellationToken cancellationToken)
        {
            ArgumentNullException.ThrowIfNull(queries);
            if (kind == ArrKind.Sonarr)
                await LoadTieFilesAsync(queries, cancellationToken).ConfigureAwait(false);
            return [.. queries.Select(Resolve)];
        }

        private async Task LoadTieFilesAsync(IReadOnlyList<ArrOwnershipQuery> queries, CancellationToken cancellationToken)
        {
            var pending = new SortedSet<ArrOwnershipCandidate>(Comparer<ArrOwnershipCandidate>.Create(
                (a, b) => a.InstanceId != b.InstanceId ? a.InstanceId.CompareTo(b.InstanceId) : a.EntryId.CompareTo(b.EntryId)));
            foreach (var query in queries)
            {
                if (resolver.HasFileMatch(query.LocalPath))
                    continue;
                var candidates = resolver.Candidates(query.LocalPath);
                if (candidates.Count < 2)
                    continue;
                foreach (var candidate in candidates.Where(c => !filesLoaded.Contains(c)))
                    pending.Add(candidate);
            }
            foreach (var candidate in pending)
            {
                filesLoaded.Add(candidate);
                var instance = byId[candidate.InstanceId].Instance;
                try
                {
                    var files = await loader.LoadEpisodeFilesAsync(instance, candidate.EntryId, folders, cancellationToken).ConfigureAwait(false);
                    resolver.AddFiles(candidate.InstanceId, files);
                }
                catch (ArrApiException e)
                {
                    filesFailed.Add(candidate);
                    LogEpisodeFilesUnavailable(logger, candidate.InstanceId, candidate.EntryId, e.Code);
                }
            }
        }

        // A tie whose episode files could not be read is not decidable now, so retryable Unknown, not Ambiguous.
        private ArrOwnership Resolve(ArrOwnershipQuery query)
        {
            var result = resolver.Resolve(query);
            if (result.Status == ArrOwnershipStatus.Ambiguous && filesFailed.Count > 0 && !resolver.HasFileMatch(query.LocalPath)
                && resolver.Candidates(query.LocalPath).Any(filesFailed.Contains))
                return ArrOwnership.Unknown;
            return result;
        }
    }
}
