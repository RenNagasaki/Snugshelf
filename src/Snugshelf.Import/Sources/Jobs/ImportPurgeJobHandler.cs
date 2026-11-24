using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Snugshelf.Core.Data;
using Snugshelf.Core.Entities;
using Snugshelf.Core.Jobs;
using Snugshelf.Core.Security;
using Snugshelf.Data;
using Snugshelf.Data.History;
using Snugshelf.Data.Security;

namespace Snugshelf.Import.Sources.Jobs;

/// <summary>Parameter von <c>import-purge</c> (Ziel = Quelle): der Admin, der <c>?purge=true</c> bestätigt hat (Audit).</summary>
public sealed record ImportPurgeJobParameters(Guid? ActorId = null);

/// <summary>
/// Job <c>import-purge</c> (D44, IMPORT „Quelle entfernen“) unter <c>import-source:{id}</c>: entfernt Quell-Items (samt
/// Suchschlüsseln und Records, FK <c>CASCADE</c>), damit die Offsets, und die geparkten Events der Quelle, baut danach
/// <c>PlayCount</c> der betroffenen Items neu auf (<see cref="IPlayCountRebuilder"/>). Gematchte Import-Events,
/// <c>ImportAccountMap</c>, Läufe und die archivierte Quelle bleiben. Eine nicht (mehr) archivierte Quelle → <c>Failed</c>
/// mit <c>import.source_not_archived</c>. Eine Transaktion, Audit <c>ImportSourcePurged</c> mit Zählern darin.
/// </summary>
public sealed class ImportPurgeJobHandler(
    IDbContextFactory<SnugshelfDbContext> contexts,
    IJobLock locks,
    IPlayCountRebuilder rebuilder,
    TimeProvider time) : IJobHandler
{
    public string Kind => JobKinds.ImportPurge;

    public async Task RunAsync(IJobContext context, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        var sourceId = context.TargetId ?? throw new JobFailedException(ImportJobErrors.InvalidParameters, "import-purge needs an import source.");
        var parameters = context.ReadParameters<ImportPurgeJobParameters>();
        await using var held = await locks.AcquireAllAsync([JobLockKeys.ImportSource(sourceId)], cancellationToken).ConfigureAwait(false);

        await using var db = await contexts.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
        var source = await db.ImportSources.AsNoTracking().SingleOrDefaultAsync(s => s.Id == sourceId, cancellationToken).ConfigureAwait(false)
            ?? throw new JobFailedException(ImportErrors.SourceNotFound, "The import source does not exist.");
        if (source.ArchivedAt is null)
            throw new JobFailedException(ImportErrors.SourceNotArchived, "The import source was reactivated, nothing purged.");

        var sourceItems = db.ImportSourceItems.Where(s => s.ImportSourceId == sourceId);
        var itemIds = await sourceItems.Where(s => s.ItemId != null).Select(s => s.ItemId!.Value).Distinct()
            .ToListAsync(cancellationToken).ConfigureAwait(false);
        var records = await db.ImportRecords.CountAsync(r => sourceItems.Any(s => s.Id == r.ImportSourceItemId), cancellationToken).ConfigureAwait(false);
        var parked = await db.PlayEvents.Where(e => e.ImportSourceId == sourceId && e.ItemId == null)
            .ExecuteDeleteAsync(cancellationToken).ConfigureAwait(false);
        var removed = await sourceItems.ExecuteDeleteAsync(cancellationToken).ConfigureAwait(false);

        foreach (var chunk in itemIds.Chunk(PlayCountRebuild.BlockSize))
            await rebuilder.RebuildAsync(db, null, chunk, cancellationToken).ConfigureAwait(false);

        var counters = new Dictionary<string, long>
        {
            ["source-items"] = removed,
            ["records"] = records,
            ["parked-events"] = parked,
            ["items-rebuilt"] = itemIds.Count,
        };
        var detail = new JsonObject { ["importSourceId"] = sourceId, ["type"] = source.Type };
        foreach (var (key, value) in counters)
            detail[key] = value;
        SecurityAuditService.Add(db, new SecurityAuditEntry(SecurityAuditKind.ImportSourcePurged, detail, ActorId: parameters.ActorId), time.GetUtcNow());
        await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
        context.SetResult(counters);
        context.ReportProgress(1);
    }
}

/// <summary>Fehlercodes der Import-Jobs, die nicht in <see cref="ImportErrors"/> stehen (allgemein wie bei den anderen Jobs).</summary>
public static class ImportJobErrors
{
    public const string InvalidParameters = "jobs.invalid_parameters";
}
