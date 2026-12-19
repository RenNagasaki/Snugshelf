using System.Linq.Expressions;
using Microsoft.EntityFrameworkCore;
using Snugshelf.Core.Entities;
using Snugshelf.Data;
using Snugshelf.Data.Housekeeping;
using Snugshelf.Data.Lifecycle;

namespace Snugshelf.Streaming.LiveTv.Schedule.Maintenance;

/// <summary>
/// <c>housekeeping</c> step <c>channel-programs</c> (decision Q7): deletes programs that ended more than
/// <see cref="Retention"/> ago, except per <see cref="ScheduleOrder.Random"/> entry every program of its newest
/// <see cref="ScheduleEntry.MinRepeatDistance"/> groups with content, which the random history reads (the engine stamps
/// every program of a group with its entry, and group ids grow with time per channel). Deletes in batches of
/// <see cref="HousekeepingOptions.BatchSize"/> with the condition in the same <c>DELETE</c>; never reads <c>db.Items</c>.
/// </summary>
public sealed class ChannelProgramRetentionStep(HousekeepingOptions options) : IHousekeepingStep
{
    /// <summary>Longer than the longest block occurrence (a weekly block plus a DST hour), which a resume reads.</summary>
    public static readonly TimeSpan Retention = TimeSpan.FromDays(8);

    public string Name => "channel-programs";

    public int Order => 65;

    public async Task<HousekeepingStepResult> RunAsync(SnugshelfDbContext db, HousekeepingContext context, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(db);
        ArgumentNullException.ThrowIfNull(context);
        var now = context.Now;
        var cutoff = now - Retention;
        var randomEntries = db.ScheduleEntries.Where(e => e.Order == ScheduleOrder.Random && e.MinRepeatDistance != null);
        var randomIds = randomEntries.Select(e => (Guid?)e.Id);

        var deleted = await DeleteBatchAsync(db,
            p => p.EndsAt < cutoff && !(p.EntryId != null && randomIds.Contains(p.EntryId)),
            options.BatchSize, cancellationToken).ConfigureAwait(false);
        if (deleted >= options.BatchSize)
            return new HousekeepingStepResult(deleted, More: true);

        var withOldPrograms = await randomEntries
            .Where(e => db.ChannelPrograms.Any(p => p.EntryId == e.Id && p.EndsAt < cutoff))
            .OrderBy(e => e.Id)
            .Select(e => new { e.Id, Distance = e.MinRepeatDistance!.Value })
            .ToListAsync(cancellationToken).ConfigureAwait(false);
        foreach (var entry in withOldPrograms)
        {
            cancellationToken.ThrowIfCancellationRequested();
            Guid? entryId = entry.Id;
            // Only groups with content started by now count: a rebuild drops later ones, the history before now must stay whole.
            var keepFrom = await db.ChannelPrograms.AsNoTracking()
                .Where(p => p.EntryId == entryId && p.Role == ProgramRole.Content && p.StartsAt <= now)
                .Select(p => p.GroupId)
                .Distinct()
                .OrderByDescending(g => g)
                .Skip(Math.Max(entry.Distance, 1) - 1)
                .Select(g => (long?)g)
                .FirstOrDefaultAsync(cancellationToken).ConfigureAwait(false);
            if (keepFrom is not { } fromGroup)
                continue;
            deleted += await DeleteBatchAsync(db,
                p => p.EntryId == entryId && p.EndsAt < cutoff && p.GroupId < fromGroup,
                options.BatchSize - deleted, cancellationToken).ConfigureAwait(false);
            if (deleted >= options.BatchSize)
                return new HousekeepingStepResult(deleted, More: true);
        }
        return new HousekeepingStepResult(deleted);
    }

    // HousekeepingDelete.BatchAsync needs an Entity (Guid id); ChannelProgram has a long identity, same single-statement pattern.
    private static Task<int> DeleteBatchAsync(SnugshelfDbContext db, Expression<Func<ChannelProgram, bool>> condition, int batchSize,
        CancellationToken cancellationToken)
    {
        var ids = db.ChannelPrograms.Where(condition).OrderBy(p => p.Id).Take(batchSize).Select(p => p.Id);
        return db.ChannelPrograms.Where(p => ids.Contains(p.Id)).ExecuteDeleteAsync(cancellationToken);
    }
}
