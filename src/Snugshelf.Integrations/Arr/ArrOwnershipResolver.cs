using System.Globalization;
using System.Text;
using Snugshelf.Core.Catalogue;
using Snugshelf.Core.Paths;

namespace Snugshelf.Integrations.Arr;

/// <summary>
/// What one instance contributes to a snapshot. Entry <see cref="ArrEntryIds.LocalPath"/> is the mapped local path, or
/// <c>null</c> when the entry cannot be placed locally (no path, no fitting mapping). <paramref name="Files"/> are the
/// files known so far, with their mapped <see cref="ArrFile.LocalPath"/>.
/// </summary>
public sealed record ArrOwnershipSource(
    Guid InstanceId, ArrInstanceState State, IReadOnlyList<ArrEntryIds> Entries, IReadOnlyList<ArrFile> Files);

/// <summary>An entry whose mapped path contains a queried file at the deepest depth found.</summary>
public sealed record ArrOwnershipCandidate(Guid InstanceId, int EntryId);

/// <summary>
/// The ownership rules of D145, without I/O. Candidates of a file are the entries whose mapped path contains it at the
/// deepest depth, found by walking the parent chain (O(depth)). Then:
/// 1. exactly one instance reports the exact file: <c>Owned</c>;
/// 2. otherwise exactly one candidate, every instance <c>Ok</c>, no contradicting external ids: <c>Owned</c>;
/// 3. several candidates: <c>Ambiguous</c>;
/// 4. no candidate: <c>Unknown</c> when an instance is not <c>Ok</c> or an unmapped entry may be the item, else <c>None</c>;
/// 5. anything else: <c>Unknown</c>.
/// Paths compare ordinally after NFC normalization, so *arr and the scanner may disagree on the Unicode form.
/// </summary>
public sealed class ArrOwnershipResolver
{
    private readonly Dictionary<string, List<ArrOwnershipCandidate>> entriesByPath = new(StringComparer.Ordinal);
    private readonly Dictionary<string, List<(Guid InstanceId, int EntryId, int FileId)>> filesByPath = new(StringComparer.Ordinal);
    private readonly Dictionary<ArrOwnershipCandidate, ArrEntryIds> entries = [];
    private readonly List<ArrEntryIds> unmapped = [];
    private readonly bool allOk;

    public ArrOwnershipResolver(IEnumerable<ArrOwnershipSource> sources)
    {
        ArgumentNullException.ThrowIfNull(sources);
        allOk = true;
        foreach (var source in sources)
        {
            if (source.State != ArrInstanceState.Ok)
                allOk = false;
            foreach (var entry in source.Entries)
            {
                var key = new ArrOwnershipCandidate(source.InstanceId, entry.Id);
                entries[key] = entry;
                if (Normalize(entry.LocalPath) is { } path)
                    Add(entriesByPath, path, key);
                else
                    unmapped.Add(entry);
            }
            AddFiles(source.InstanceId, source.Files);
        }
    }

    /// <summary><c>true</c> when every instance answered.</summary>
    public bool Complete => allOk;

    /// <summary>Adds files loaded later (Sonarr episode files of a tie). Files without a local path are ignored.</summary>
    public void AddFiles(Guid instanceId, IEnumerable<ArrFile> files)
    {
        ArgumentNullException.ThrowIfNull(files);
        foreach (var file in files)
        {
            if (Normalize(file.LocalPath) is not { } path)
                continue;
            var list = filesByPath.TryGetValue(path, out var existing) ? existing : filesByPath[path] = [];
            if (!list.Any(f => f.InstanceId == instanceId && f.FileId == file.Id))
                list.Add((instanceId, file.OwnerId, file.Id));
        }
    }

    /// <summary>The entries at the deepest entry path that contains <paramref name="localPath"/>; empty when none does.</summary>
    public IReadOnlyList<ArrOwnershipCandidate> Candidates(string localPath)
    {
        ArgumentNullException.ThrowIfNull(localPath);
        for (var path = Normalize(localPath); path is not null; path = LocalPaths.Parent(path))
        {
            if (entriesByPath.TryGetValue(path, out var found))
                return found;
        }
        return [];
    }

    /// <summary>Did an instance report <paramref name="localPath"/> as one of its files?</summary>
    public bool HasFileMatch(string localPath) =>
        Normalize(localPath) is { } path && filesByPath.ContainsKey(path);

    public ArrOwnership Resolve(ArrOwnershipQuery query)
    {
        ArgumentNullException.ThrowIfNull(query);
        var path = Normalize(query.LocalPath);
        if (path is null)
            return ArrOwnership.Unknown;

        if (filesByPath.TryGetValue(path, out var matches))
        {
            if (matches.Count == 1)
                return ArrOwnership.Owned(matches[0].InstanceId, matches[0].EntryId, matches[0].FileId);
            return ArrOwnership.Ambiguous;
        }

        if (!allOk)
            return ArrOwnership.Unknown;

        var candidates = Candidates(path);
        switch (candidates.Count)
        {
            case 1:
                var candidate = candidates[0];
                return Contradicts(query.ExternalIds, entries[candidate])
                    ? ArrOwnership.Unknown
                    : ArrOwnership.Owned(candidate.InstanceId, candidate.EntryId);
            case > 1:
                return ArrOwnership.Ambiguous;
        }

        if (query.ExternalIds.Count == 0 ? unmapped.Count > 0 : unmapped.Any(e => SharesId(query.ExternalIds, e)))
            return ArrOwnership.Unknown;
        return ArrOwnership.None;
    }

    private static string? Normalize(string? path) =>
        LocalPaths.NormalizeLocal(path) is { } local ? local.Normalize(NormalizationForm.FormC) : null;

    private static void Add<T>(Dictionary<string, List<T>> map, string key, T value)
    {
        if (!map.TryGetValue(key, out var list))
            map[key] = list = [];
        list.Add(value);
    }

    private static IEnumerable<(string Provider, string? Value)> Ids(ArrEntryIds entry) =>
    [
        (TransitionalCatalogue.TmdbProviderId, entry.TmdbId?.ToString(CultureInfo.InvariantCulture)),
        ("tvdb", entry.TvdbId?.ToString(CultureInfo.InvariantCulture)),
        ("imdb", entry.ImdbId),
    ];

    private static bool Contradicts(IReadOnlyDictionary<string, string> itemIds, ArrEntryIds entry) =>
        Ids(entry).Any(id => id.Value is not null && itemIds.TryGetValue(id.Provider, out var value)
            && !string.Equals(value, id.Value, StringComparison.OrdinalIgnoreCase));

    private static bool SharesId(IReadOnlyDictionary<string, string> itemIds, ArrEntryIds entry) =>
        Ids(entry).Any(id => id.Value is not null && itemIds.TryGetValue(id.Provider, out var value)
            && string.Equals(value, id.Value, StringComparison.OrdinalIgnoreCase));
}
