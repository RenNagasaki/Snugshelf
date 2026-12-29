using Microsoft.EntityFrameworkCore;
using Snugshelf.Core.Entities;
using Snugshelf.Data.Addons;
using Snugshelf.Data.Housekeeping;
using Snugshelf.Data.Lifecycle;

namespace Snugshelf.Data.YouTube;

/// <summary>
/// Housekeeping step <c>youtube-old-rows</c>: the limits of the rows nothing refreshes any more, also before the copy ran
/// (seen ids <see cref="MaxAge"/> after the last sighting, title and channel id after the last title refresh or the link,
/// mutes of a link that long in <c>needs-relink</c>), then <see cref="YouTubeOldRows.ClearAllAsync"/>.
/// </summary>
public sealed class YouTubeOldRowsStep(YouTubeOldRows oldRows, HousekeepingOptions options) : IHousekeepingStep
{
    public static readonly TimeSpan MaxAge = TimeSpan.FromDays(30);

    public string Name => "youtube-old-rows";

    public int Order => 67;

    public async Task<HousekeepingStepResult> RunAsync(SnugshelfDbContext db, HousekeepingContext context, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(db);
        ArgumentNullException.ThrowIfNull(context);
        var cutoff = context.Now - MaxAge;
        await AddonRowLock.TakeAsync(db, YouTubeStoreLayout.AddonId, cancellationToken).ConfigureAwait(false);
        var links = db.YouTubeAccountLinks;
        var seen = await HousekeepingDelete.BatchAsync(db.YouTubeSeenVideos, v => v.SeenAt < cutoff, options.BatchSize, cancellationToken).ConfigureAwait(false);
        var mutes = await HousekeepingDelete.BatchAsync(db.YouTubeChannelMutes,
            m => links.Any(l => l.UserId == m.UserId && l.State == YouTubeAccountLink.NeedsRelink && l.NeedsRelinkSince <= cutoff),
            options.BatchSize, cancellationToken).ConfigureAwait(false);
        await links.Where(l => (l.Title != null || l.GoogleChannelId != null)
                && (l.TitleRefreshedAt < cutoff || (l.TitleRefreshedAt == null && l.LinkedAt < cutoff)))
            .ExecuteUpdateAsync(u => u.SetProperty(l => l.Title, (string?)null).SetProperty(l => l.GoogleChannelId, (string?)null), cancellationToken)
            .ConfigureAwait(false);
        var stale = await oldRows.ClearAllAsync(db, options.BatchSize, cancellationToken).ConfigureAwait(false);
        return HousekeepingDelete.Combine(seen, mutes, stale);
    }
}
