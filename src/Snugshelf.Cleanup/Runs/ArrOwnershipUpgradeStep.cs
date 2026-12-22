using Microsoft.EntityFrameworkCore;
using Snugshelf.Cleanup.Rules;
using Snugshelf.Core.Cleanup;
using Snugshelf.Core.Entities;
using Snugshelf.Data;
using Snugshelf.Data.Cleanup;
using Snugshelf.Data.Lifecycle;

namespace Snugshelf.Cleanup.Runs;

/// <summary>
/// One-time upgrade of D145 in start slot 12, before <see cref="CleanupStartupStep"/> resumes <c>Executing</c> candidates
/// (steps of a slot run ordered by name). While <c>ServerSettings.ArrOwnershipCheckedAt</c> is <c>null</c>, every armed rule
/// that depends on *arr ownership (<c>DeleteViaArr</c> or <c>inArrMonitored</c>) goes into DryRun with
/// <c>cleanup.rule.arr_changed</c> and an admin notice; the marker is set in the same transaction, so it runs once.
/// </summary>
public sealed class ArrOwnershipUpgradeStep(IDbContextFactory<SnugshelfDbContext> contexts, ManagerDependentRules rules, TimeProvider time) : IStartupStep
{
    public int Slot => StartupSlots.CleanupRuns;

    public string Name => "cleanup-arr-ownership";

    public async Task RunAsync(CancellationToken cancellationToken)
    {
        await using var db = await contexts.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
        var settings = await db.ServerSettings.SingleOrDefaultAsync(s => s.Id == ServerSettings.SingletonId, cancellationToken).ConfigureAwait(false);
        if (settings is null || settings.ArrOwnershipCheckedAt is not null)
            return;
        var now = time.GetUtcNow();
        var armed = await rules.ArmedAsync(db, null, cancellationToken).ConfigureAwait(false);
        await CleanupRuleTransitions.ToDryRunAsync(db, armed, CleanupDryRunReasons.ArrChanged, now, cancellationToken).ConfigureAwait(false);
        settings.ArrOwnershipCheckedAt = now;
        await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
    }
}
