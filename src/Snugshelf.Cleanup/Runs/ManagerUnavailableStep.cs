using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Snugshelf.Cleanup.Rules;
using Snugshelf.Core.Cleanup;
using Snugshelf.Data;
using Snugshelf.Data.Cleanup;
using Snugshelf.Data.Lifecycle;

namespace Snugshelf.Cleanup.Runs;

/// <summary>
/// ADDONS.md 9.2 for media managers (plan <c>m8-ext-requests-managers</c> decision 10) in start slot 12, every start, after
/// <c>cleanup-arr-ownership</c> and before <c>cleanup-runs</c> (steps of a slot run ordered by name): every armed rule that
/// depends on manager ownership (<see cref="ManagerDependentRules.DependsOnManager"/>) goes into DryRun with
/// <c>cleanup.rule.manager_unavailable</c> and an admin notice per rule while a manager row has no available manager or
/// one of its libraries has a content kind no available manager serves. Arming it again is up to the admin once the addon
/// is back (D145 (4)).
/// </summary>
public sealed class ManagerUnavailableStep(
    IDbContextFactory<SnugshelfDbContext> contexts,
    ManagerOwnership ownership,
    ManagerDependentRules rules,
    TimeProvider time) : IStartupStep
{
    public int Slot => StartupSlots.CleanupRuns;

    public string Name => "cleanup-manager-unavailable";

    public async Task RunAsync(CancellationToken cancellationToken)
    {
        await using var db = await contexts.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        var armed = await rules.ArmedAsync(db, null, cancellationToken).ConfigureAwait(false);
        if (armed.Count == 0)
            return;
        var services = await ownership.LoadServicesAsync(cancellationToken).ConfigureAwait(false);
        var links = await (from link in db.CleanupRuleLibraries
                           join library in db.Libraries on link.LibraryId equals library.Id
                           where armed.Contains(link.RuleId)
                           select new { link.RuleId, library.Type })
            .ToListAsync(cancellationToken).ConfigureAwait(false);
        var kinds = links.ToLookup(l => l.RuleId, l => ownership.ContentKindOf(l.Type));
        var affected = armed.Where(id => services.Blocks(kinds[id])).ToList();
        if (affected.Count == 0)
            return;
        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
        await CleanupRuleTransitions.ToDryRunAsync(db, affected, CleanupDryRunReasons.ManagerUnavailable, time.GetUtcNow(), cancellationToken)
            .ConfigureAwait(false);
        await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
    }
}

/// <summary>Registration of <see cref="ManagerUnavailableStep"/>; the main session calls it from <c>CleanupModule</c>.</summary>
public static class ManagerUnavailableStepModule
{
    public static IServiceCollection AddManagerUnavailableStep(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.AddSingleton<IStartupStep, ManagerUnavailableStep>();
        return services;
    }
}
