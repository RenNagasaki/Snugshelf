using Snugshelf.Core.Entities;

namespace Snugshelf.Core.Cleanup;

/// <summary>Rangfolge der Aktionen (DELETION_RULES „Ein Kandidat pro Item“): <c>NotifyOnly</c> &lt; <c>MoveToTrash</c> &lt; <c>DeleteViaArr</c> &lt; <c>DeleteFiles</c>.</summary>
public static class CleanupActions
{
    /// <summary>Kleiner = sanfter. Einzige Stelle für den Vergleich, nie über den Zahlenwert des Enums.</summary>
    public static int Gentleness(CleanupAction action) => action switch
    {
        CleanupAction.NotifyOnly => 0,
        CleanupAction.MoveToTrash => 1,
        CleanupAction.DeleteViaManager => 2,
        CleanupAction.DeleteFiles => 3,
        _ => throw new ArgumentOutOfRangeException(nameof(action), action, null),
    };

    /// <summary>
    /// The pinned name of an action in stored columns, audit <c>Detail.action</c> and notice texts: <c>DeleteViaArr</c>
    /// for <see cref="CleanupAction.DeleteViaManager"/> (a stored and public value that stays), else the member name.
    /// </summary>
    public static string StoredName(CleanupAction action) =>
        action == CleanupAction.DeleteViaManager ? DeleteViaArrName : action.ToString();

    /// <summary>Reads a stored action written by <see cref="StoredName"/>.</summary>
    public static CleanupAction FromStored(string value) =>
        value == DeleteViaArrName ? CleanupAction.DeleteViaManager : Enum.Parse<CleanupAction>(value);

    private const string DeleteViaArrName = "DeleteViaArr";

    /// <summary>Die sanfteste der Aktionen.</summary>
    public static CleanupAction Gentlest(IEnumerable<CleanupAction> actions)
    {
        ArgumentNullException.ThrowIfNull(actions);
        return actions.MinBy(Gentleness);
    }
}

/// <summary>Ordnung der Schritte eines Kandidaten (DELETION_RULES §EXECUTING). Vergleiche nur hier.</summary>
public static class CleanupSteps
{
    public static int Order(CleanupStep step) => step switch
    {
        CleanupStep.None => 0,
        CleanupStep.Verified => 1,
        CleanupStep.FilesDeleting => 2,
        CleanupStep.FilesDeleted => 3,
        CleanupStep.Unmonitored => 4,
        CleanupStep.EntryRemoved => 5,
        CleanupStep.Done => 6,
        _ => throw new ArgumentOutOfRangeException(nameof(step), step, null),
    };

    public static bool IsBefore(CleanupStep step, CleanupStep other) => Order(step) < Order(other);
}

/// <summary>Gründe von <see cref="CleanupCandidate.ReleasedReason"/>.</summary>
public static class CleanupReleaseReasons
{
    /// <summary>Keine scharfe Regel trifft mehr (Regel geändert, in den DryRun, erneut geschaut).</summary>
    public const string Rule = "rule";

    /// <summary>Ein Kandidat einer höheren Ebene oder mit späterem <c>DeleteAt</c> hat ihn verdrängt (D106 (4), (5)).</summary>
    public const string Superseded = "superseded";

    /// <summary>Das Item ist nicht mehr da.</summary>
    public const string Removed = "removed";
}

/// <summary>Werte für <see cref="CleanupRule.DryRunReason"/> (Codes mit Text in <c>cleanup.json</c>).</summary>
public static class CleanupDryRunReasons
{
    public const string NoLibrary = "cleanup.rule.no_library";
    public const string UserSetChanged = "cleanup.rule.user_set_changed";
    public const string ArrChanged = "cleanup.rule.arr_changed";
    public const string Changed = "cleanup.rule.changed";

    /// <summary>A library of the rule has a type not registered at this start (its addon is disabled or missing, ADDONS.md 9.2).</summary>
    public const string LibraryTypeUnavailable = "cleanup.rule.library_type_unavailable";

    /// <summary>The rule needs a media manager that is not available (ADDONS.md 9.2); also the code of the admin notice.</summary>
    public const string ManagerUnavailable = CleanupErrors.RuleManagerUnavailable;
}

/// <summary>Aktive Zustände eines Kandidaten (partielle Unique-Indexe).</summary>
public static class CleanupCandidateStates
{
    public static bool IsActive(CleanupCandidateState state) =>
        state is CleanupCandidateState.Pending or CleanupCandidateState.Executing;

    public static readonly IReadOnlyList<CleanupCandidateState> Final =
    [
        CleanupCandidateState.Kept, CleanupCandidateState.Released, CleanupCandidateState.Deleted, CleanupCandidateState.Failed,
    ];
}
