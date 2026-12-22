using Microsoft.EntityFrameworkCore;
using Snugshelf.Core.Cleanup;
using Snugshelf.Core.Entities;
using Snugshelf.Core.Integrations.Registries;
using Snugshelf.Core.Data;
using Snugshelf.Core.Items.Kinds;
using Snugshelf.Core.Libraries;
using Snugshelf.Data;
using Snugshelf.Data.Cleanup;
using Snugshelf.Data.Integrations;

namespace Snugshelf.Cleanup.Rules;

/// <summary>
/// Rules whose effect depends on which media manager service owns a file (D145): armed <c>DeleteViaArr</c> rules and armed
/// rules with an <c>inArrMonitored</c> condition (stored names). The content kind of a library comes from its type
/// (<see cref="ILibraryTypeRegistry.ContentKindOf"/>, read on use).
/// </summary>
public sealed class ManagerDependentRules(ILibraryTypeRegistry libraryTypes)
{
    /// <summary>The content kind of libraries of <paramref name="libraryType"/>, <c>null</c> for types without one (clips).</summary>
    public ContentKind? KindOf(string libraryType) => libraryTypes.ContentKindOf(libraryType);

    /// <summary>Does the rule depend on media manager ownership?</summary>
    public static bool DependsOnManager(CleanupAction action, string? conditions) =>
        action == CleanupAction.DeleteViaManager || CleanupConditions.UsesField(CleanupConditions.Parse(conditions), CleanupConditionFields.ManagerMonitored);

    /// <summary>
    /// Ids of the armed rules that depend on media manager ownership; with <paramref name="kind"/> only those with a library of that
    /// content kind (rules of the other kind stay armed).
    /// </summary>
    public async Task<IReadOnlyList<Guid>> ArmedAsync(SnugshelfDbContext db, ContentKind? kind, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(db);
        var armed = await db.CleanupRules.AsNoTracking().Where(r => !r.DryRun).Select(r => new { r.Id, r.Action, r.Conditions })
            .ToListAsync(cancellationToken).ConfigureAwait(false);
        var dependent = armed.Where(r => DependsOnManager(r.Action, r.Conditions)).Select(r => r.Id).ToList();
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
/// Cleanup's reaction to a change of a media manager service (D145, <see cref="IExternalServiceChangeParticipant"/>): only
/// for a service with the point <c>media-manager</c>, under <c>cleanup-run</c>, create, delete and changes of base URL or
/// ownership settings put the armed rules that depend on manager ownership and have a library of any of the change's
/// content kinds into DryRun with <c>cleanup.rule.arr_changed</c> (admin notice per rule); a service without a content kind
/// covers no library and moves none. Deleting such a service is refused with <see cref="ServiceChangeCodes.InstanceBusy"/> while an
/// <c>Executing</c> candidate has a file deleted through it. A service without the point reaches nothing here.
/// </summary>
public sealed class ManagerChangeParticipant(ManagerDependentRules rules) : IExternalServiceChangeParticipant
{
    public IReadOnlyList<string> LockKeys(ExternalServiceChange change)
    {
        ArgumentNullException.ThrowIfNull(change);
        return Reacts(change) ? [JobLockKeys.CleanupRun] : [];
    }

    public async Task<string?> ApplyAsync(SnugshelfDbContext db, ExternalServiceChange change, DateTimeOffset now, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(db);
        ArgumentNullException.ThrowIfNull(change);
        if (!Reacts(change))
            return null;
        if (change.Change == ExternalServiceChangeKind.Deleted && await IsBusyAsync(db, change.ServiceId, cancellationToken).ConfigureAwait(false))
            return ServiceChangeCodes.InstanceBusy;
        var affected = new SortedSet<Guid>();
        foreach (var content in change.ContentKinds.Distinct())
            affected.UnionWith(await rules.ArmedAsync(db, content, cancellationToken).ConfigureAwait(false));
        if (affected.Count > 0)
            await CleanupRuleTransitions.ToDryRunAsync(db, [.. affected], CleanupDryRunReasons.ArrChanged, now, cancellationToken).ConfigureAwait(false);
        return null;
    }

    private static bool Reacts(ExternalServiceChange change) => change.AffectsOwnership && change.HasPoint(ServicePoints.MediaManager);

    private static async Task<bool> IsBusyAsync(SnugshelfDbContext db, Guid instanceId, CancellationToken cancellationToken)
    {
        var executing = await db.CleanupCandidates.AsNoTracking()
            .Where(c => c.State == CleanupCandidateState.Executing && c.Action == CleanupAction.DeleteViaManager && c.FilesDeleted != "[]")
            .Select(c => c.FilesDeleted).ToListAsync(cancellationToken).ConfigureAwait(false);
        // A legacy element names no service any more: it may be this one, so the deletion waits.
        return executing.Any(json => CleanupFiles.Read(json).Any(f => f.LegacyKeys || f.ServiceId == instanceId));
    }
}
