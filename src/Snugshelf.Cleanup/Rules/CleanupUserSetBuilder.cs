using Snugshelf.Core.Entities;

namespace Snugshelf.Cleanup.Rules;

/// <summary>Ein User, wie die Zählmenge ihn braucht (aus <c>User</c>, ohne Systemuser).</summary>
public sealed record CleanupUserFacts(Guid Id, string Name, bool IsGuest, bool Disabled, DateTimeOffset? LastActivityAt);

/// <summary>
/// Zählmenge einer Regel (D27, DELETION_RULES „Alle User“), rein. Ergebnis je User: die Regel-Bibliotheken, in denen er
/// zählt; die Sicht je Item (Bibliothekszugriff, Altersfreigabe) prüft erst <see cref="CleanupCountedUser.CountsFor"/>.
/// <list type="bullet">
/// <item><c>Automatic</c>: nicht gesperrt, aktiv (<c>LastActivityAt</c> in <paramref name="activeUserDays"/>) oder einer
/// <c>ParallelMode</c>-Quelle der Bibliothek zugeordnet; ohne Gäste bei <c>ExcludeGuests</c> und ohne <c>Exclude</c> (beides
/// vor der ParallelMode-Regel). <c>Include</c> zählt immer, auch inaktiv oder als Gast, nur nie gesperrt.</item>
/// <item><c>Explicit</c>: nur die gewählten (<c>Include</c>), ohne Aktivitätsregel, gesperrte fallen heraus.</item>
/// </list>
/// </summary>
public static class CleanupUserSetBuilder
{
    public static IReadOnlyDictionary<Guid, IReadOnlySet<Guid>> Build(
        CleanupRule rule,
        IReadOnlyCollection<Guid> libraryIds,
        IReadOnlyList<CleanupUserFacts> users,
        IReadOnlyList<CleanupRuleUser> ruleUsers,
        IReadOnlyDictionary<Guid, IReadOnlySet<Guid>> parallelUsersByLibrary,
        DateTimeOffset now,
        int activeUserDays)
    {
        ArgumentNullException.ThrowIfNull(rule);
        ArgumentNullException.ThrowIfNull(libraryIds);
        ArgumentNullException.ThrowIfNull(users);
        ArgumentNullException.ThrowIfNull(ruleUsers);
        ArgumentNullException.ThrowIfNull(parallelUsersByLibrary);
        var modes = ruleUsers.Where(r => r.RuleId == rule.Id).ToDictionary(r => r.UserId, r => r.Mode);
        var activeSince = now.AddDays(-activeUserDays);
        var result = new Dictionary<Guid, IReadOnlySet<Guid>>();
        foreach (var user in users.Where(u => !u.Disabled))
        {
            var mode = modes.TryGetValue(user.Id, out var m) ? m : (CleanupRuleUserMode?)null;
            HashSet<Guid> counted;
            if (mode == CleanupRuleUserMode.Include)
            {
                counted = [.. libraryIds];
            }
            else if (rule.UserSet == CleanupUserSet.Explicit || mode == CleanupRuleUserMode.Exclude || (user.IsGuest && rule.ExcludeGuests))
            {
                continue;
            }
            else
            {
                var active = user.LastActivityAt is { } at && at >= activeSince;
                counted = [.. libraryIds.Where(l => active || (parallelUsersByLibrary.TryGetValue(l, out var mapped) && mapped.Contains(user.Id)))];
            }
            if (counted.Count > 0)
                result[user.Id] = counted;
        }
        return result;
    }
}
