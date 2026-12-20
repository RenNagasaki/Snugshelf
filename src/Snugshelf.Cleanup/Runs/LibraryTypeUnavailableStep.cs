using Microsoft.EntityFrameworkCore;
using Snugshelf.Core.Cleanup;
using Snugshelf.Core.Libraries;
using Snugshelf.Data;
using Snugshelf.Data.Cleanup;
using Snugshelf.Data.Lifecycle;

namespace Snugshelf.Cleanup.Runs;

/// <summary>
/// ADDONS.md 9.2 in start slot 12 (after the library types froze in step 8a): every armed rule with a library whose type
/// is not registered at this start (its addon is disabled or missing) goes into DryRun with
/// <c>cleanup.rule.library_type_unavailable</c> and an admin notice per rule. Arming it again is up to the admin once
/// the addon is back.
/// </summary>
public sealed class LibraryTypeUnavailableStep(IDbContextFactory<SnugshelfDbContext> contexts, ILibraryTypeRegistry libraryTypes, TimeProvider time)
    : IStartupStep
{
    public int Slot => StartupSlots.CleanupRuns;

    public string Name => "cleanup-library-type";

    public async Task RunAsync(CancellationToken cancellationToken)
    {
        await using var db = await contexts.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        var links = await (from link in db.CleanupRuleLibraries
                           join rule in db.CleanupRules on link.RuleId equals rule.Id
                           join library in db.Libraries on link.LibraryId equals library.Id
                           where !rule.DryRun
                           select new { link.RuleId, library.Type })
            .ToListAsync(cancellationToken).ConfigureAwait(false);
        var affected = links.Where(l => !libraryTypes.IsRegistered(l.Type)).Select(l => l.RuleId).Distinct().ToList();
        if (affected.Count == 0)
            return;
        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
        await CleanupRuleTransitions.ToDryRunAsync(db, affected, CleanupDryRunReasons.LibraryTypeUnavailable, time.GetUtcNow(), cancellationToken)
            .ConfigureAwait(false);
        await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
    }
}
