using System.Text.Json;
using Snugshelf.Cleanup.Api;
using Snugshelf.Core.Cleanup;
using Snugshelf.Core.Entities;

namespace Snugshelf.Cleanup.Rules;

/// <summary>
/// Vorlagen für typische Maintainerr-Szenarien (ROADMAP M4 „Regel-Vorlagen“, Review M-9): gültige Eingaben für
/// <c>POST /cleanup/rules</c> ohne Bibliotheken (die wählt der Admin). Texte unter <c>admin.cleanup.templates.&lt;key&gt;</c> (WebUI).
/// </summary>
public static class CleanupRuleTemplates
{
    public const string WatchedDays = "watched-days";
    public const string NeverWatchedDays = "never-watched-days";
    public const string DiskLow = "disk-low";

    public static IReadOnlyList<CleanupRuleTemplate> All { get; } =
    [
        new(WatchedDays, new CleanupRuleInput(
            Name: "Watched by everyone 30 days ago",
            Scope: CleanupScope.Movie,
            Action: CleanupAction.MoveToTrash,
            GraceDays: 7,
            Conditions: And(Leaf(CleanupConditionFields.WatchedBy, CleanupConditionOps.Equal, "allUsers"),
                Leaf(CleanupConditionFields.WatchedDaysAgo, CleanupConditionOps.Greater, 30)))),
        new(NeverWatchedDays, new CleanupRuleInput(
            Name: "Never watched, added 90 days ago",
            Scope: CleanupScope.Movie,
            Action: CleanupAction.MoveToTrash,
            GraceDays: 14,
            Conditions: And(Leaf(CleanupConditionFields.WatchedBy, CleanupConditionOps.Equal, "noUser"),
                Leaf(CleanupConditionFields.AddedDaysAgo, CleanupConditionOps.Greater, 90)))),
        new(DiskLow, new CleanupRuleInput(
            Name: "Disk low: watched by everyone",
            Scope: CleanupScope.Movie,
            Action: CleanupAction.DeleteFiles,
            GraceDays: 3,
            Conditions: And(Leaf(CleanupConditionFields.DiskFreePercent, CleanupConditionOps.Less, 10),
                Leaf(CleanupConditionFields.WatchedBy, CleanupConditionOps.Equal, "allUsers")))),
    ];

    private static CleanupConditionNode And(params CleanupConditionNode[] children) => new(CleanupConditionOps.And, children);

    private static CleanupConditionNode Leaf<T>(string field, string op, T value) =>
        new(Field: field, Op: op, Value: JsonSerializer.SerializeToElement(value, CleanupConditions.Json));
}
