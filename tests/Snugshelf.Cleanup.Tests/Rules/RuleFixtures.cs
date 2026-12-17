using System.Text.Json;
using Snugshelf.Cleanup.Rules;
using Snugshelf.Core.Cleanup;
using Snugshelf.Core.Entities;
using Snugshelf.Core.Items;

namespace Snugshelf.Cleanup.Tests.Rules;

/// <summary>Bausteine der Tabellentests: Bedingungen, Items, User und eine Auswertung über Zählmenge und Evaluator.</summary>
internal static class RuleFixtures
{
    public static readonly DateTimeOffset Now = new(2026, 11, 25, 12, 0, 0, TimeSpan.Zero);

    public static readonly Guid Lib = Guid.Parse("0195f000-0000-7000-8000-000000000001");

    public static CleanupConditionNode And(params CleanupConditionNode[] children) => new(CleanupConditionOps.And, children);

    public static CleanupConditionNode Or(params CleanupConditionNode[] children) => new(CleanupConditionOps.Or, children);

    public static CleanupConditionNode Leaf<T>(string field, string op, T value) =>
        new(Field: field, Op: op, Value: JsonSerializer.SerializeToElement(value, CleanupConditions.Json));

    public static CleanupConditionNode Never(string field) => new(Field: field, Op: CleanupConditionOps.Never);

    public static CleanupConditionNode WatchedBy(string mode) => Leaf(CleanupConditionFields.WatchedBy, CleanupConditionOps.Equal, mode);

    public static CleanupRule Rule(CleanupScope scope = CleanupScope.Movie, CleanupUserSet set = CleanupUserSet.Automatic, bool excludeGuests = true) =>
        new() { Name = "r", NameKey = "R", Scope = scope, UserSet = set, ExcludeGuests = excludeGuests };

    public static CleanupItemSnapshot Movie(string title = "Film", int? age = null, DateTimeOffset? added = null, DateTimeOffset? reactivated = null,
        Guid? library = null) =>
        new(Guid.CreateVersion7(), library ?? Lib, TestKinds.Movie, title, added ?? Now.AddDays(-400), reactivated, EffectiveAgeRating: age);

    public static CleanupItemSnapshot Episode(string title, int? age = null) => new(Guid.CreateVersion7(), Lib, TestKinds.Episode, title, Now.AddDays(-400),
        EffectiveAgeRating: age);

    /// <summary>Ein User mit Sicht: <paramref name="libraries"/> = Bibliothekszugriff (leer = <see cref="Lib"/>).</summary>
    public sealed record TestUser(CleanupUserFacts Facts, ItemViewer Viewer);

    public static TestUser User(string name, int? maxAge = null, bool guest = false, bool disabled = false, int? activeDaysAgo = 1,
        params Guid[] libraries)
    {
        var id = Guid.CreateVersion7();
        var access = new HashSet<Guid>(libraries.Length == 0 ? [Lib] : libraries);
        return new TestUser(new CleanupUserFacts(id, name, guest, disabled, activeDaysAgo is { } days ? Now.AddDays(-days) : null),
            new ItemViewer(id, false, access, maxAge, UnratedPolicy.Show));
    }

    public static CleanupUserState Seen(int daysAgo, int plays = 1) =>
        new(Watched: true, WatchedChangedAt: Now.AddDays(-daysAgo), LastPlayedAt: Now.AddDays(-daysAgo), PlayCount: plays);

    /// <summary>Zählmenge bauen (wie der Matcher, mit <see cref="CleanupUserSetBuilder"/>) und eine Einheit auswerten.</summary>
    public static CleanupVerdict Evaluate(
        CleanupRule rule,
        CleanupConditionNode conditions,
        CleanupUnit unit,
        IReadOnlyList<TestUser> users,
        IReadOnlyDictionary<(Guid, Guid), CleanupUserState>? states = null,
        IReadOnlyList<CleanupRuleUser>? ruleUsers = null,
        IReadOnlyDictionary<Guid, IReadOnlySet<Guid>>? parallel = null,
        CleanupKeep? keep = null,
        bool activePlayback = false,
        CleanupArrState arr = default,
        IReadOnlyDictionary<Guid, double?>? free = null,
        DateTimeOffset? now = null,
        IReadOnlyList<Guid>? ruleLibraries = null)
    {
        var at = now ?? Now;
        var counted = CleanupUserSetBuilder.Build(rule, ruleLibraries ?? [Lib], [.. users.Select(u => u.Facts)],
            ruleUsers ?? [], parallel ?? new Dictionary<Guid, IReadOnlySet<Guid>>(), at, activeUserDays: 90);
        var counting = users.Where(u => counted.ContainsKey(u.Facts.Id)).Select(u => new CleanupCountedUser(u.Facts.Id, u.Viewer, counted[u.Facts.Id])).ToList();
        var context = new CleanupEvaluationContext(rule, conditions, counting, at, free);
        return CleanupEvaluator.Evaluate(context, unit, new CleanupUnitFacts(states ?? new Dictionary<(Guid, Guid), CleanupUserState>(), keep, activePlayback, arr));
    }

    public static CleanupUnit Unit(CleanupItemSnapshot item) => new(item, [item]);

    public static Dictionary<(Guid, Guid), CleanupUserState> States(params (CleanupItemSnapshot Item, TestUser User, CleanupUserState State)[] rows) =>
        rows.ToDictionary(r => (r.Item.Id, r.User.Facts.Id), r => r.State);
}
