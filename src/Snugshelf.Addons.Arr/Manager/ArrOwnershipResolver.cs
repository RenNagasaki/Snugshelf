using System.Globalization;
using System.Text;
using Snugshelf.Addons.Abstractions.Managers;

namespace Snugshelf.Addons.Arr;

/// <summary>
/// What one instance contributes to a snapshot. Entry <see cref="ArrEntryIds.LocalPath"/> is the mapped local path, or
/// <c>null</c> when the entry cannot be placed locally (no path, no fitting mapping). <paramref name="Files"/> are the
/// files known so far, with their mapped <see cref="ArrFile.LocalPath"/>.
/// </summary>
internal sealed record ArrOwnershipSource(
    Guid InstanceId, ArrInstanceState State, IReadOnlyList<ArrEntryIds> Entries, IReadOnlyList<ArrFile> Files);

/// <summary>An entry whose mapped path contains a queried file at the deepest depth found.</summary>
internal sealed record ArrOwnershipCandidate(Guid InstanceId, int EntryId);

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
internal sealed class ArrOwnershipResolver
{
    private const string ImdbProviderId = "imdb";

    private readonly Dictionary<string, List<ArrOwnershipCandidate>> _entriesByPath = new(StringComparer.Ordinal);
    private readonly Dictionary<string, List<(Guid InstanceId, int EntryId, int FileId)>> _filesByPath = new(StringComparer.Ordinal);
    private readonly Dictionary<ArrOwnershipCandidate, ArrEntryIds> _entries = [];
    private readonly List<ArrEntryIds> _unmapped = [];

    public ArrOwnershipResolver(IEnumerable<ArrOwnershipSource> sources)
    {
        ArgumentNullException.ThrowIfNull(sources);
        Complete = true;
        foreach (var source in sources)
        {
            if (source.State != ArrInstanceState.Ok)
                Complete = false;
            foreach (var entry in source.Entries)
            {
                var candidate = new ArrOwnershipCandidate(source.InstanceId, entry.Id);
                _entries[candidate] = entry;
                if (Normalize(entry.LocalPath) is { } path)
                    Add(_entriesByPath, path, candidate);
                else
                    _unmapped.Add(entry);
            }
            AddFiles(source.InstanceId, source.Files);
        }
    }

    /// <summary><c>true</c> when every instance answered.</summary>
    public bool Complete { get; }

    /// <summary>Adds files loaded later (Sonarr episode files of a tie). Files without a local path are ignored.</summary>
    public void AddFiles(Guid instanceId, IEnumerable<ArrFile> files)
    {
        ArgumentNullException.ThrowIfNull(files);
        foreach (var file in files)
        {
            if (Normalize(file.LocalPath) is not { } path)
                continue;
            if (!_filesByPath.TryGetValue(path, out var known) || !known.Any(f => f.InstanceId == instanceId && f.FileId == file.Id))
                Add(_filesByPath, path, (instanceId, file.OwnerId, file.Id));
        }
    }

    /// <summary>The entries at the deepest entry path that contains <paramref name="localPath"/>; empty when none does.</summary>
    public IReadOnlyList<ArrOwnershipCandidate> Candidates(string localPath)
    {
        ArgumentNullException.ThrowIfNull(localPath);
        for (var path = Normalize(localPath); path is not null; path = LocalPaths.Parent(path))
        {
            if (_entriesByPath.TryGetValue(path, out var found))
                return found;
        }
        return [];
    }

    /// <summary>Whether an instance reported <paramref name="localPath"/> as one of its files.</summary>
    public bool HasFileMatch(string localPath) => Normalize(localPath) is { } path && _filesByPath.ContainsKey(path);

    public OwnershipResult Resolve(OwnershipQuery query)
    {
        ArgumentNullException.ThrowIfNull(query);
        if (Normalize(query.LocalPath) is not { } path)
            return OwnershipResult.Unknown;

        if (_filesByPath.TryGetValue(path, out var matches))
        {
            return matches is [var match]
                ? OwnershipResult.Owned(match.InstanceId, ArrKeys.Format(match.EntryId), ArrKeys.Format(match.FileId))
                : OwnershipResult.Ambiguous;
        }

        if (!Complete)
            return OwnershipResult.Unknown;

        var candidates = Candidates(path);
        if (candidates.Count > 1)
            return OwnershipResult.Ambiguous;
        if (candidates is [var candidate])
        {
            return Contradicts(query.ExternalIds, _entries[candidate])
                ? OwnershipResult.Unknown
                : OwnershipResult.Owned(candidate.InstanceId, ArrKeys.Format(candidate.EntryId));
        }
        return (query.ExternalIds.Count == 0 ? _unmapped.Count > 0 : _unmapped.Any(e => SharesId(query.ExternalIds, e)))
            ? OwnershipResult.Unknown
            : OwnershipResult.None;
    }

    private static string? Normalize(string? path) =>
        LocalPaths.NormalizeLocal(path) is { } local ? local.Normalize(NormalizationForm.FormC) : null;

    private static void Add<T>(Dictionary<string, List<T>> map, string path, T value)
    {
        if (!map.TryGetValue(path, out var list))
            map[path] = list = [];
        list.Add(value);
    }

    private static IEnumerable<(string Provider, string? Value)> Ids(ArrEntryIds entry) =>
    [
        (ArrNames.TmdbProviderId, entry.TmdbId?.ToString(CultureInfo.InvariantCulture)),
        (ArrNames.TvdbProviderId, entry.TvdbId?.ToString(CultureInfo.InvariantCulture)),
        (ImdbProviderId, entry.ImdbId),
    ];

    private static bool Contradicts(IReadOnlyDictionary<string, string> itemIds, ArrEntryIds entry) =>
        Ids(entry).Any(id => id.Value is not null && itemIds.TryGetValue(id.Provider, out var value)
            && !string.Equals(value, id.Value, StringComparison.OrdinalIgnoreCase));

    private static bool SharesId(IReadOnlyDictionary<string, string> itemIds, ArrEntryIds entry) =>
        Ids(entry).Any(id => id.Value is not null && itemIds.TryGetValue(id.Provider, out var value)
            && string.Equals(value, id.Value, StringComparison.OrdinalIgnoreCase));
}
