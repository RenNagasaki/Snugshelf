using Microsoft.EntityFrameworkCore;
using Snugshelf.Core.Data;
using Snugshelf.Core.Jobs;
using Snugshelf.Data;
using Snugshelf.Data.History;

namespace Snugshelf.Import.Sources.Jobs;

/// <summary>
/// Neuaufbau von <c>PlayCount</c>/<c>LastPlayedAt</c> für alle Items mit Zustand, Event oder gematchtem Quell-Item (D31,
/// Review N-8): in Blöcken zu <see cref="BlockSize"/> Items, je Block eine Transaktion, über <see cref="IPlayCountRebuilder"/>.
/// Eine Logik für den Job <c>rebuild-playcounts</c> und das CLI <c>snugshelf db rebuild-playcounts</c>. Kollidiert ein
/// Block mit einer gleichzeitigen Änderung (<c>Version</c>), wird er bis zu dreimal neu gelesen.
/// </summary>
public static class PlayCountRebuild
{
    public const int BlockSize = 500;

    private const int Attempts = 3;

    public static async Task<IReadOnlyDictionary<string, long>> RunAsync(
        IDbContextFactory<SnugshelfDbContext> contexts, IPlayCountRebuilder rebuilder, Action<double>? progress, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(contexts);
        ArgumentNullException.ThrowIfNull(rebuilder);
        List<Guid> itemIds;
        await using (var db = await contexts.CreateDbContextAsync(cancellationToken).ConfigureAwait(false))
        {
            var states = await db.UserItemStates.AsNoTracking().Select(s => s.ItemId).Distinct().ToListAsync(cancellationToken).ConfigureAwait(false);
            var events = await db.PlayEvents.AsNoTracking().Where(e => e.ItemId != null).Select(e => e.ItemId!.Value).Distinct()
                .ToListAsync(cancellationToken).ConfigureAwait(false);
            var matched = await db.ImportSourceItems.AsNoTracking().Where(s => s.ItemId != null).Select(s => s.ItemId!.Value).Distinct()
                .ToListAsync(cancellationToken).ConfigureAwait(false);
            itemIds = [.. states.Union(events).Union(matched).Order()];
        }

        var blocks = 0;
        foreach (var block in itemIds.Chunk(BlockSize))
        {
            for (var attempt = 1; ; attempt++)
            {
                try
                {
                    await using var db = await contexts.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
                    await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
                    await rebuilder.RebuildAsync(db, null, block, cancellationToken).ConfigureAwait(false);
                    await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
                    await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
                    break;
                }
                catch (DbUpdateConcurrencyException) when (attempt < Attempts)
                {
                    // Neuer Kontext, Block neu lesen.
                }
            }
            blocks++;
            progress?.Invoke(Math.Min(1d, (double)blocks * BlockSize / itemIds.Count));
        }
        progress?.Invoke(1);
        return new Dictionary<string, long> { ["items-rebuilt"] = itemIds.Count, ["blocks"] = blocks };
    }
}

/// <summary>
/// Job <c>rebuild-playcounts</c> (Admin über <c>POST /jobs</c>) unter allen <c>import-source:*</c> aufsteigend (Review M-4),
/// damit kein Lauf oder Neuabgleich zugleich Offsets schreibt. Arbeit in <see cref="PlayCountRebuild"/>.
/// </summary>
public sealed class RebuildPlayCountsJobHandler(
    IDbContextFactory<SnugshelfDbContext> contexts,
    IJobLock locks,
    IPlayCountRebuilder rebuilder) : IJobHandler
{
    public string Kind => JobKinds.RebuildPlayCounts;

    public async Task RunAsync(IJobContext context, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        await using var held = await ImportSourceLocks.AcquireAllSourcesAsync(contexts, locks, cancellationToken).ConfigureAwait(false);
        var counters = await PlayCountRebuild.RunAsync(contexts, rebuilder, context.ReportProgress, cancellationToken).ConfigureAwait(false);
        context.SetResult(counters);
    }
}

/// <summary>Die Locks aller Quellen (auch archivierter, der Neuabgleich arbeitet weiter, D44) in globaler Reihenfolge.</summary>
public static class ImportSourceLocks
{
    public static async Task<IAsyncDisposable> AcquireAllSourcesAsync(IDbContextFactory<SnugshelfDbContext> contexts, IJobLock locks, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(contexts);
        ArgumentNullException.ThrowIfNull(locks);
        List<Guid> ids;
        await using (var db = await contexts.CreateDbContextAsync(cancellationToken).ConfigureAwait(false))
            ids = await db.ImportSources.AsNoTracking().Select(s => s.Id).ToListAsync(cancellationToken).ConfigureAwait(false);
        return await locks.AcquireAllAsync(ids.Select(JobLockKeys.ImportSource), cancellationToken).ConfigureAwait(false);
    }
}
