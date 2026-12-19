using Microsoft.EntityFrameworkCore;
using Snugshelf.Core.Cleanup;
using Snugshelf.Core.Entities;
using Snugshelf.Core.Integrations;
using Snugshelf.Core.Data;
using Snugshelf.Core.Items.Kinds;
using Snugshelf.Core.Libraries;
using Snugshelf.Data;
using Snugshelf.Data.Cleanup;
using Snugshelf.Data.Integrations;

namespace Snugshelf.Cleanup.Rules;

/// <summary>
/// Rules whose effect depends on which *arr instance owns a file (D145): armed <c>DeleteViaArr</c> rules and armed rules with
/// an <c>inArrMonitored</c> condition. The content kind of a library comes from its type handler
/// (<see cref="LibraryContentKinds"/>).
/// </summary>
public sealed class ArrDependentRules(IEnumerable<ILibraryTypeHandler> handlers)
{
    private readonly IReadOnlyDictionary<string, ContentKind?> _kinds = LibraryContentKinds.Map(handlers);

    /// <summary>The content kind of libraries of <paramref name="libraryType"/>, <c>null</c> for types without one (clips).</summary>
    public ContentKind? KindOf(string libraryType) => _kinds.GetValueOrDefault(libraryType);

    /// <summary>Does the rule depend on *arr ownership?</summary>
    public static bool DependsOnArr(CleanupAction action, string? conditions) =>
        action == CleanupAction.DeleteViaManager || CleanupConditions.UsesField(CleanupConditions.Parse(conditions), CleanupConditionFields.ManagerMonitored);

    /// <summary>
    /// Ids of the armed rules that depend on *arr ownership; with <paramref name="kind"/> only those with a library of that
    /// content kind (rules of the other kind stay armed).
    /// </summary>
    public async Task<IReadOnlyList<Guid>> ArmedAsync(SnugshelfDbContext db, ContentKind? kind, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(db);
        var armed = await db.CleanupRules.AsNoTracking().Where(r => !r.DryRun).Select(r => new { r.Id, r.Action, r.Conditions })
            .ToListAsync(cancellationToken).ConfigureAwait(false);
        var dependent = armed.Where(r => DependsOnArr(r.Action, r.Conditions)).Select(r => r.Id).ToList();
        if (kind is null || dependent.Count == 0)
            return dependent;
        var types = await (from link in db.CleanupRuleLibraries
                           join library in db.Libraries on link.LibraryId equals library.Id
                           where dependent.Contains(link.RuleId)
                           select new { link.RuleId, library.Type })
            .ToListAsync(cancellationToken).ConfigureAwait(false);
        return [.. types.Where(t => KindOf(t.Type) == kind).Select(t => t.RuleId).Distinct().Order()];
    }
}

/// <summary>
/// Cleanup's reaction to a service change (D145, <see cref="IExternalServiceChangeParticipant"/>): under <c>cleanup-run</c>,
/// create, delete and changes of base URL or settings (path mappings, <c>RemoveEntryAfterDelete</c>) put the armed rules
/// that depend on *arr ownership and have a library of the service's content kind into DryRun with
/// <c>cleanup.rule.arr_changed</c> (admin notice per rule); a service without a content kind covers no library and moves
/// none. Deleting a service is refused with <c>arr.instance_busy</c> while an <c>Executing</c> candidate has a file deleted
/// through it.
/// </summary>
public sealed class ArrInstanceChangeParticipant(ArrDependentRules rules) : IExternalServiceChangeParticipant
{
    public IReadOnlyList<string> LockKeys(ExternalServiceChange change)
    {
        ArgumentNullException.ThrowIfNull(change);
        return change.AffectsOwnership ? [JobLockKeys.CleanupRun] : [];
    }

    public async Task<string?> ApplyAsync(SnugshelfDbContext db, ExternalServiceChange change, DateTimeOffset now, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(db);
        ArgumentNullException.ThrowIfNull(change);
        if (!change.AffectsOwnership)
            return null;
        if (change.Change == ExternalServiceChangeKind.Deleted && await IsBusyAsync(db, change.ServiceId, cancellationToken).ConfigureAwait(false))
            return ArrInstanceCodes.InstanceBusy;
        if (change.ContentKind is not { } content)
            return null;
        var affected = await rules.ArmedAsync(db, content, cancellationToken).ConfigureAwait(false);
        await CleanupRuleTransitions.ToDryRunAsync(db, affected, CleanupDryRunReasons.ArrChanged, now, cancellationToken).ConfigureAwait(false);
        return null;
    }

    private static async Task<bool> IsBusyAsync(SnugshelfDbContext db, Guid instanceId, CancellationToken cancellationToken)
    {
        var executing = await db.CleanupCandidates.AsNoTracking()
            .Where(c => c.State == CleanupCandidateState.Executing && c.Action == CleanupAction.DeleteViaManager && c.FilesDeleted != "[]")
            .Select(c => c.FilesDeleted).ToListAsync(cancellationToken).ConfigureAwait(false);
        return executing.Any(json => CleanupFiles.Read(json).Any(f => f.InstanceId == instanceId));
    }
}
