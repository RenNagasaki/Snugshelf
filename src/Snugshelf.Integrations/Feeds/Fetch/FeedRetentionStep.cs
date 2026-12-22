using Microsoft.EntityFrameworkCore;
using Snugshelf.Core.Notifications;
using Snugshelf.Data;
using Snugshelf.Data.Housekeeping;
using Snugshelf.Data.Lifecycle;

namespace Snugshelf.Integrations.Feeds.Fetch;

/// <summary>
/// Housekeeping step <c>feed-retention</c> (decisions 15 and 22 of plan <c>m8-ext-import-feeds</c>): a source without a follow
/// whose <c>LastFetchedAt</c>, or the creation time in its GUIDv7 id when never fetched, is older than
/// <see cref="FeedFetchRules.RetentionAge"/> (one statement with the <c>NOT EXISTS</c> follow condition, entries cascade); an
/// entry unavailable that long; per source the entries beyond the <see cref="FeedFetchRules.MaxEntriesPerSource"/> newest;
/// then the <c>feed-entry</c> notifications whose entry is gone. <c>FeedEntryState</c> rows stay.
/// </summary>
public sealed class FeedRetentionStep(HousekeepingOptions options) : IHousekeepingStep
{
    public string Name => "feed-retention";

    public int Order => 63;

    public async Task<HousekeepingStepResult> RunAsync(SnugshelfDbContext db, HousekeepingContext context, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(db);
        ArgumentNullException.ThrowIfNull(context);
        var cutoff = FeedFetchRules.RetentionCutoff(context.Now);
        var cutoffId = FeedFetchRules.FirstVersion7At(cutoff);
        var follows = db.FeedFollows;
        var sources = await HousekeepingDelete.BatchAsync(db.FeedSources,
            s => !follows.Any(f => f.FeedSourceId == s.Id)
                && ((s.LastFetchedAt != null && s.LastFetchedAt < cutoff) || (s.LastFetchedAt == null && s.Id.CompareTo(cutoffId) < 0)),
            options.BatchSize, cancellationToken).ConfigureAwait(false);
        var unavailable = await HousekeepingDelete.BatchAsync(db.FeedEntries, e => e.UnavailableAt != null && e.UnavailableAt < cutoff,
            options.BatchSize, cancellationToken).ConfigureAwait(false);
        var capped = await CapAsync(db, cancellationToken).ConfigureAwait(false);
        var notifications = await GoneNotificationsAsync(db, cancellationToken).ConfigureAwait(false);
        return HousekeepingDelete.Combine(sources, unavailable, capped, notifications);
    }

    private async Task<HousekeepingStepResult> CapAsync(SnugshelfDbContext db, CancellationToken cancellationToken)
    {
        var over = await db.FeedEntries.GroupBy(e => e.FeedSourceId).Where(g => g.Count() > FeedFetchRules.MaxEntriesPerSource).Select(g => g.Key)
            .ToListAsync(cancellationToken).ConfigureAwait(false);
        var results = new List<HousekeepingStepResult>();
        foreach (var sourceId in over)
        {
            var kept = db.FeedEntries.Where(e => e.FeedSourceId == sourceId).OrderByDescending(e => e.PublishedAt).ThenByDescending(e => e.Id)
                .Take(FeedFetchRules.MaxEntriesPerSource).Select(e => e.Id);
            results.Add(await HousekeepingDelete.BatchAsync(db.FeedEntries, e => e.FeedSourceId == sourceId && !kept.Contains(e.Id), options.BatchSize,
                cancellationToken).ConfigureAwait(false));
        }
        return HousekeepingDelete.Combine([.. results]);
    }

    /// <summary>A <c>feed-entry</c> row whose entry is gone is hidden by its details source but would still count as unread.</summary>
    private async Task<HousekeepingStepResult> GoneNotificationsAsync(SnugshelfDbContext db, CancellationToken cancellationToken)
    {
        const string prefix = FeedFetchJob.DedupePrefix;
        var rows = await db.UserNotifications.AsNoTracking().Where(n => n.Kind == NotificationKinds.FeedEntry)
            .Select(n => new { n.Id, n.DedupeKey }).ToListAsync(cancellationToken).ConfigureAwait(false);
        var byEntry = rows.Select(r => (r.Id, Entry: r.DedupeKey.StartsWith(prefix, StringComparison.Ordinal)
                && Guid.TryParseExact(r.DedupeKey[prefix.Length..], "D", out var entry) ? entry : (Guid?)null))
            .ToList();
        var gone = byEntry.Where(r => r.Entry is null).Select(r => r.Id).ToList();
        foreach (var chunk in byEntry.Where(r => r.Entry is not null).Chunk(500))
        {
            var ids = chunk.Select(r => r.Entry!.Value).Distinct().ToList();
            var present = (await db.FeedEntries.Where(e => ids.Contains(e.Id)).Select(e => e.Id).ToListAsync(cancellationToken).ConfigureAwait(false)).ToHashSet();
            gone.AddRange(chunk.Where(r => !present.Contains(r.Entry!.Value)).Select(r => r.Id));
        }
        var deleted = 0;
        foreach (var chunk in gone.Chunk(Math.Max(1, options.BatchSize)))
            deleted += await db.UserNotifications.Where(n => chunk.Contains(n.Id)).ExecuteDeleteAsync(cancellationToken).ConfigureAwait(false);
        return new HousekeepingStepResult(deleted);
    }
}
