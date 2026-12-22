using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Snugshelf.Addons.Abstractions.Feeds;
using Snugshelf.Core.Entities;
using Snugshelf.Core.Feeds;
using Snugshelf.Core.Items;
using Snugshelf.Core.Jobs;
using Snugshelf.Core.Notifications;
using Snugshelf.Data;
using Snugshelf.Integrations.Feeds.Registries;

namespace Snugshelf.Integrations.Feeds.Fetch;

/// <summary>
/// Job <c>feed-fetch</c> (decision 8 of plan <c>m8-ext-import-feeds</c>): fetches the sources with at least one follow
/// whose addon is available, the job's target alone or every one, one at a time in <c>LastFetchedAt</c> order (never
/// fetched first). A success stores new entries (an existing external id stays as it is), applies the availability of a
/// complete result (<see cref="FeedFetchRules.Availability"/>) and then sets <c>FailedRuns = 0</c>, <c>LastFetchedAt</c>,
/// <c>FetchState</c> and a returned title or thumbnail; a failed call adds one to <c>FailedRuns</c> and keeps everything
/// else. Each new entry notifies <c>feed-entry</c> once per follower (<see cref="FeedFetchRules.Notifies"/>).
/// Counters: sources, fetched, failed, skipped, new-entries, notifications.
/// </summary>
public sealed class FeedFetchJob(
    IDbContextFactory<SnugshelfDbContext> contexts,
    IFeedSourceRegistry registry,
    IFeedSourceSnapshots snapshots,
    IFeedSources sources,
    IItemVisibilityCache visibility,
    INotificationPublisher notifications,
    TimeProvider time) : IJobHandler
{
    public const string PayloadEntryId = "entryId";

    public string Kind => JobKinds.FeedFetch;

    public const string DedupePrefix = "feed-entry:";

    public static string DedupeKey(Guid entryId) => DedupePrefix + entryId.ToString("D");

    private sealed record SourceRow(Guid Id, string AddonId, string ExternalId, string? FetchState, DateTimeOffset? LastFetchedAt);

    private sealed record NewEntry(Guid Id, DateTimeOffset PublishedAt);

    private sealed record Follower(Guid UserId, Guid LibraryId, DateTimeOffset CreatedAt);

    public async Task RunAsync(IJobContext context, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        var target = context.TargetType == JobTargetTypes.FeedSource ? context.TargetId : null;
        context.SetResult(await RunAsync(target, context.ReportProgress, cancellationToken).ConfigureAwait(false));
    }

    /// <summary>One run: the source <paramref name="feedSourceId"/> alone, or every followed source when it is <c>null</c>.</summary>
    public async Task<IReadOnlyDictionary<string, long>> RunAsync(Guid? feedSourceId, Action<double>? progress, CancellationToken cancellationToken)
    {
        var snapshot = await snapshots.TakeAsync(cancellationToken).ConfigureAwait(false);
        var addons = registry.Available(snapshot).Select(i => i.AddonId).ToList();
        List<SourceRow> rows;
        await using (var db = await contexts.CreateDbContextAsync(cancellationToken).ConfigureAwait(false))
        {
            var query = db.FeedSources.AsNoTracking()
                .Where(s => addons.Contains(s.AddonId) && db.FeedFollows.Any(f => f.FeedSourceId == s.Id));
            if (feedSourceId is { } id)
                query = query.Where(s => s.Id == id);
            rows = await query.OrderBy(s => s.LastFetchedAt != null).ThenBy(s => s.LastFetchedAt).ThenBy(s => s.Id)
                .Select(s => new SourceRow(s.Id, s.AddonId, s.ExternalId, s.FetchState, s.LastFetchedAt))
                .ToListAsync(cancellationToken).ConfigureAwait(false);
        }
        var counters = new Dictionary<string, long>(StringComparer.Ordinal)
        {
            ["sources"] = rows.Count, ["fetched"] = 0, ["failed"] = 0, ["skipped"] = 0, ["new-entries"] = 0, ["notifications"] = 0,
        };
        var done = 0;
        foreach (var row in rows)
        {
            await FetchAsync(row, counters, cancellationToken).ConfigureAwait(false);
            progress?.Invoke((double)++done / rows.Count);
        }
        return counters;
    }

    private async Task FetchAsync(SourceRow row, Dictionary<string, long> counters, CancellationToken cancellationToken)
    {
        if (sources.For(row.AddonId) is not { } source)
        {
            counters["skipped"]++;
            return;
        }
        FeedFetchResult result;
        try
        {
            result = await source.FetchAsync(new FeedFetchContext(row.ExternalId, row.FetchState, row.LastFetchedAt), cancellationToken).ConfigureAwait(false);
        }
        catch (FeedSourceFailedException)
        {
            await using var db = await contexts.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
            await db.FeedSources.Where(s => s.Id == row.Id).ExecuteUpdateAsync(u => u.SetProperty(s => s.FailedRuns, s => s.FailedRuns + 1), cancellationToken)
                .ConfigureAwait(false);
            counters["failed"]++;
            return;
        }
        var now = SnugshelfDbContext.TruncateToMicroseconds(time.GetUtcNow());
        var added = await StoreAsync(row, result, now, cancellationToken).ConfigureAwait(false);
        if (added is null)
        {
            counters["skipped"]++;
            return;
        }
        counters["fetched"]++;
        counters["new-entries"] += added.Count;
        counters["notifications"] += await NotifyAsync(row.Id, added, now, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>The entries inserted by this fetch; <c>null</c> when the source row went away meanwhile (retention).</summary>
    private async Task<List<NewEntry>?> StoreAsync(SourceRow row, FeedFetchResult result, DateTimeOffset now, CancellationToken cancellationToken)
    {
        await using var db = await contexts.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        var stored = await db.FeedEntries.AsNoTracking().Where(e => e.FeedSourceId == row.Id)
            .Select(e => new StoredFeedEntry(e.Id, e.ExternalId, e.UnavailableAt != null)).ToListAsync(cancellationToken).ConfigureAwait(false);
        var known = stored.Select(e => e.ExternalId).ToHashSet(StringComparer.Ordinal);
        var fresh = result.Entries.Where(e => !known.Contains(e.ExternalId)).Select(e => new FeedEntry
        {
            FeedSourceId = row.Id,
            ExternalId = e.ExternalId,
            Title = e.Title,
            PublishedAt = SnugshelfDbContext.TruncateToMicroseconds(FeedFetchRules.StoredPublishedAt(e.PublishedAt, now)),
            ThumbnailUrl = e.ThumbnailUrl,
            FetchedAt = now,
        }).ToList();
        var added = await InsertAsync(db, row.Id, fresh, cancellationToken).ConfigureAwait(false);
        if (added is null)
            return null;

        var (mark, clear) = FeedFetchRules.Availability(stored, result.Entries.Select(e => e.ExternalId).ToHashSet(StringComparer.Ordinal), result.Complete);
        foreach (var chunk in mark.Chunk(500))
        {
            await db.FeedEntries.Where(e => chunk.Contains(e.Id) && e.UnavailableAt == null)
                .ExecuteUpdateAsync(u => u.SetProperty(e => e.UnavailableAt, now), cancellationToken).ConfigureAwait(false);
        }
        foreach (var chunk in clear.Chunk(500))
        {
            await db.FeedEntries.Where(e => chunk.Contains(e.Id))
                .ExecuteUpdateAsync(u => u.SetProperty(e => e.UnavailableAt, (DateTimeOffset?)null), cancellationToken).ConfigureAwait(false);
        }

        // The source row is written last, so a crash before it refetches with the old fetch state.
        var updated = await db.FeedSources.Where(s => s.Id == row.Id).ExecuteUpdateAsync(u => u
            .SetProperty(s => s.FailedRuns, 0)
            .SetProperty(s => s.LastFetchedAt, now)
            .SetProperty(s => s.FetchState, result.FetchState)
            .SetProperty(s => s.Title, s => result.Title ?? s.Title)
            .SetProperty(s => s.ThumbnailUrl, s => result.ThumbnailUrl ?? s.ThumbnailUrl), cancellationToken).ConfigureAwait(false);
        return updated == 0 ? null : added;
    }

    /// <summary>
    /// Inserts the entries in one save; when that fails (an entry another writer inserted, or the source deleted), one by
    /// one, where an existing external id counts as existing. <c>null</c> when the source row is gone.
    /// </summary>
    private async Task<List<NewEntry>?> InsertAsync(SnugshelfDbContext db, Guid sourceId, List<FeedEntry> fresh, CancellationToken cancellationToken)
    {
        if (fresh.Count == 0)
            return [];
        db.FeedEntries.AddRange(fresh);
        try
        {
            await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
            return [.. fresh.Select(e => new NewEntry(e.Id, e.PublishedAt))];
        }
        catch (DbUpdateException)
        {
            db.ChangeTracker.Clear();
        }
        var added = new List<NewEntry>();
        foreach (var entry in fresh)
        {
            db.FeedEntries.Add(entry);
            try
            {
                await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
                added.Add(new NewEntry(entry.Id, entry.PublishedAt));
            }
            catch (DbUpdateException)
            {
                db.ChangeTracker.Clear();
                if (!await db.FeedSources.AnyAsync(s => s.Id == sourceId, cancellationToken).ConfigureAwait(false))
                    return null;
            }
        }
        return added;
    }

    /// <summary>
    /// Each enabled follower whose library is visible to them gets one <c>feed-entry</c> per new entry that notifies, targeted
    /// at the earliest such follow's library. Returns the number of notifications created.
    /// </summary>
    private async Task<long> NotifyAsync(Guid sourceId, List<NewEntry> added, DateTimeOffset now, CancellationToken cancellationToken)
    {
        if (added.Count == 0)
            return 0;
        List<Follower> followers;
        await using (var db = await contexts.CreateDbContextAsync(cancellationToken).ConfigureAwait(false))
        {
            followers = await db.FeedFollows.AsNoTracking()
                .Where(f => f.FeedSourceId == sourceId && db.Users.Any(u => u.Id == f.UserId && !u.Disabled && !u.IsSystem)
                    && db.Libraries.Any(l => l.Id == f.LibraryId && l.DeletingAt == null))
                .OrderBy(f => f.CreatedAt).ThenBy(f => f.Id)
                .Select(f => new Follower(f.UserId, f.LibraryId, f.CreatedAt)).ToListAsync(cancellationToken).ConfigureAwait(false);
        }
        long created = 0;
        foreach (var user in followers.GroupBy(f => f.UserId))
        {
            var viewer = await visibility.GetViewerAsync(user.Key, allowAdmin: false, cancellationToken).ConfigureAwait(false);
            if (viewer is null)
                continue;
            var visible = user.Where(f => viewer.LibraryIds.Contains(f.LibraryId)).ToList();
            foreach (var entry in added.OrderBy(e => e.PublishedAt).ThenBy(e => e.Id))
            {
                if (visible.FirstOrDefault(f => FeedFetchRules.Notifies(entry.PublishedAt, f.CreatedAt, now, unavailable: false)) is not { } follow)
                    continue;
                var draft = new NotificationDraft(user.Key, NotificationKinds.FeedEntry, DedupeKey(entry.Id),
                    new JsonObject { [PayloadEntryId] = entry.Id.ToString("D") }, TargetLibraryId: follow.LibraryId);
                if (await notifications.PublishAsync(draft, cancellationToken).ConfigureAwait(false))
                    created++;
            }
        }
        return created;
    }
}
