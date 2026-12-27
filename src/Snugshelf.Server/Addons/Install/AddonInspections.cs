using System.Security.Cryptography;
using System.Text.RegularExpressions;
using Snugshelf.Server.Addons.Packages;

namespace Snugshelf.Server.Addons.Install;

/// <summary>A live inspection: what was staged in <see cref="Folder"/> and what the commit needs again.</summary>
internal sealed class StagedInspection(AddonInspection inspection, string folder, long sequence, bool isFirstParty, FolderChecks folderChecks)
{
    public AddonInspection Inspection { get; } = inspection;

    /// <summary>Staged from the first-party bundle (<see cref="AddonInspectRequest.IsFirstParty"/>).</summary>
    public bool IsFirstParty { get; } = isFirstParty;

    /// <summary>The folder digests the inspection computed, reused by the commit.</summary>
    public FolderChecks FolderChecks { get; } = folderChecks;

    /// <summary><c>/config/addons/.staging/&lt;token&gt;</c>.</summary>
    public string Folder { get; } = folder;

    public long Sequence { get; } = sequence;

    /// <summary>A commit holds it: neither eviction nor expiry deletes its folder meanwhile.</summary>
    public bool Committing { get; set; }
}

/// <summary>
/// The live inspections in memory (lost at a restart, matching "expires at every start"): at most
/// <see cref="MaxLive"/>, a newer one evicts the oldest. Tokens come from <see cref="RandomNumberGenerator"/>; a token off
/// the pattern is never looked up, so it never reaches a path.
/// </summary>
internal sealed partial class AddonInspections
{
    public const int MaxLive = 3;

    private readonly Dictionary<string, StagedInspection> _live = new(StringComparer.Ordinal);
    private readonly Lock _gate = new();
    private long _sequence;

    [GeneratedRegex("^[0-9a-f]{32}$", RegexOptions.CultureInvariant)]
    private static partial Regex TokenPattern();

    public static bool IsToken(string? token) => token is not null && TokenPattern().IsMatch(token);

    public static string NewToken() => Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(16));

    /// <summary>Removes the expired inspections that no commit holds; returns their folders to delete.</summary>
    public IReadOnlyList<string> TakeExpired(DateTimeOffset now)
    {
        lock (_gate)
        {
            var expired = _live.Values.Where(s => !s.Committing && s.Inspection.ExpiresAt <= now).ToList();
            foreach (var staged in expired)
                _live.Remove(staged.Inspection.Token);
            return [.. expired.Select(s => s.Folder)];
        }
    }

    /// <summary>Adds an inspection; returns the folders of the oldest ones beyond <see cref="MaxLive"/> to delete.</summary>
    public IReadOnlyList<string> Add(AddonInspection inspection, string folder, bool isFirstParty, FolderChecks folderChecks)
    {
        lock (_gate)
        {
            _live[inspection.Token] = new StagedInspection(inspection, folder, ++_sequence, isFirstParty, folderChecks);
            var evicted = new List<string>();
            while (_live.Count > MaxLive && _live.Values.Where(s => !s.Committing).MinBy(s => s.Sequence) is { } oldest)
            {
                _live.Remove(oldest.Inspection.Token);
                evicted.Add(oldest.Folder);
            }
            return evicted;
        }
    }

    /// <summary>The live inspection of <paramref name="token"/>, null when unknown, malformed or expired.</summary>
    public StagedInspection? Find(string? token, DateTimeOffset now)
    {
        if (!IsToken(token))
            return null;
        lock (_gate)
            return _live.TryGetValue(token!, out var staged) && staged.Inspection.ExpiresAt > now ? staged : null;
    }

    /// <summary>Marks the live inspection as held by a commit; null when it is gone, expired or held already.</summary>
    public StagedInspection? Hold(string token, DateTimeOffset now)
    {
        lock (_gate)
        {
            if (!_live.TryGetValue(token, out var staged) || staged.Inspection.ExpiresAt <= now || staged.Committing)
                return null;
            staged.Committing = true;
            return staged;
        }
    }

    public void Release(StagedInspection staged)
    {
        lock (_gate)
            staged.Committing = false;
    }

    public void Remove(StagedInspection staged)
    {
        lock (_gate)
            _live.Remove(staged.Inspection.Token);
    }

    public void Clear()
    {
        lock (_gate)
            _live.Clear();
    }
}

/// <summary>
/// Whether an installed version folder still has its stored content digest, computed at most once per folder and
/// stored digest for one inspection and its commit (work package scope item 6: one folder digest per addon per start).
/// </summary>
internal sealed class FolderChecks
{
    private readonly Dictionary<(string Folder, string Digest), bool> _results = [];

    public async Task<bool> MatchesAsync(string folder, string? storedDigest, CancellationToken cancellationToken)
    {
        if (storedDigest is null)
            return false;
        if (_results.TryGetValue((folder, storedDigest), out var known))
            return known;
        bool matches;
        try
        {
            var content = await AddonContentDigest.FromFolderAsync(folder, cancellationToken).ConfigureAwait(false);
            matches = string.Equals(content.Digest, storedDigest, StringComparison.Ordinal);
        }
        catch (Exception e) when (e is InvalidDataException or DirectoryNotFoundException)
        {
            matches = false;
        }
        _results[(folder, storedDigest)] = matches;
        return matches;
    }
}
