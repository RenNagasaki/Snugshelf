using Microsoft.EntityFrameworkCore;
using Snugshelf.Core.Data;
using Snugshelf.Core.Entities;
using Snugshelf.Core.Jobs;
using Snugshelf.Data;

namespace Snugshelf.Import.Sources.Jobs;

/// <summary>
/// Job <c>cleanup-import-orphans</c> (IMPORT „Quelle entfernen“, nächtliche Kette D57 und <c>POST /jobs</c>) unter allen
/// <c>import-source:*</c> aufsteigend (Review M-4): entfernt geparkte Events ohne Quell-Item (gleiches
/// <c>(ImportSourceId, SourceItemKey)</c>) und Quell-Items ohne Record und ohne Event, außer <c>MatchedBy=Manual</c> (D49).
/// Eine Transaktion, Zähler nach <c>Job.Result</c>.
/// </summary>
public sealed class CleanupImportOrphansJobHandler(IDbContextFactory<SnugshelfDbContext> contexts, IJobLock locks) : IJobHandler
{
    public string Kind => JobKinds.CleanupImportOrphans;

    public async Task RunAsync(IJobContext context, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        await using var held = await ImportSourceLocks.AcquireAllSourcesAsync(contexts, locks, cancellationToken).ConfigureAwait(false);
        await using var db = await contexts.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);

        var sourceItems = db.ImportSourceItems;
        var parked = await db.PlayEvents
            .Where(e => e.ItemId == null && e.Origin == PlayOrigin.Import
                && !sourceItems.Any(s => s.ImportSourceId == e.ImportSourceId && s.SourceItemKey == e.SourceItemKey))
            .ExecuteDeleteAsync(cancellationToken).ConfigureAwait(false);

        var records = db.ImportRecords;
        var events = db.PlayEvents;
        var orphans = await db.ImportSourceItems
            .Where(s => s.MatchedBy != ImportMatchedBy.Manual
                && !records.Any(r => r.ImportSourceItemId == s.Id)
                && !events.Any(e => e.ImportSourceId == s.ImportSourceId && e.SourceItemKey == s.SourceItemKey))
            .ExecuteDeleteAsync(cancellationToken).ConfigureAwait(false);

        await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
        context.SetResult(new Dictionary<string, long> { ["parked-events"] = parked, ["source-items"] = orphans });
        context.ReportProgress(1);
    }
}
