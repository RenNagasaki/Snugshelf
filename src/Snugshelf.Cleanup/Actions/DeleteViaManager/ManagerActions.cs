using Snugshelf.Addons.Abstractions.Managers;

namespace Snugshelf.Cleanup.Actions.DeleteViaManager;

/// <summary>
/// The rules of a stored follow-up action (<c>ExternalPendingAction</c>, decision 11) shared by the deletion step, the
/// processor of open duties and the step loop's audit.
/// </summary>
public static class ManagerActions
{
    public static bool Declares(IMediaManager manager, string actionKind)
    {
        ArgumentNullException.ThrowIfNull(manager);
        return manager.ActionKinds.Any(k => string.Equals(k.Kind, actionKind, StringComparison.Ordinal));
    }

    /// <summary>
    /// The audit <c>Detail.kind</c> of an action: the manager's detail name, else the action kind itself (the manager is not
    /// registered at this start or does not declare it).
    /// </summary>
    public static string DetailName(IMediaManager? manager, string actionKind) =>
        manager?.ActionKinds.FirstOrDefault(k => string.Equals(k.Kind, actionKind, StringComparison.Ordinal))?.AuditDetailName ?? actionKind;

    /// <summary>Done when the manager ran it or no longer knows its entry (what it does not know, it does not download again).</summary>
    public static bool IsDone(ManagerCallResult<bool> result)
    {
        ArgumentNullException.ThrowIfNull(result);
        return result.IsOk || result.Status == ManagerCallStatus.EntryNotFound;
    }
}
