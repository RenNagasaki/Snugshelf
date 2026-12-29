using Snugshelf.Addons.Abstractions.Feeds;
using Snugshelf.Addons.Abstractions.Lifecycle;

namespace Snugshelf.Addons.YouTube;

/// <summary>
/// Where the retention of one housekeeping run stands: the host creates the step anew for every call and passes only the
/// run's time.
/// </summary>
internal sealed class YouTubeRetentionProgress
{
    private readonly Lock _gate = new();
    private (DateTimeOffset Run, Guid? AfterUserId, bool LinksDone)? _next;

    /// <summary>Takes the position of the run, the start for a new one; a call that fails leaves none behind.</summary>
    public (Guid? AfterUserId, bool LinksDone) Take(DateTimeOffset run)
    {
        lock (_gate)
        {
            var next = _next;
            _next = null;
            return next is { } known && known.Run == run ? (known.AfterUserId, known.LinksDone) : (null, false);
        }
    }

    public void Continue(DateTimeOffset run, Guid? afterUserId, bool linksDone)
    {
        lock (_gate)
            _next = (run, afterUserId, linksDone);
    }
}

/// <summary>
/// Housekeeping step <c>retention</c> (D164 (5)), without any network: sightings older than <see cref="YouTubeSeenStore.MaxAge"/>,
/// watched states not changed for <see cref="StateMaxAge"/>, and for links <c>needs-relink</c> for <see cref="RelinkMaxAge"/> the
/// own channel id, title and mutes. One call handles <see cref="LinksPerCall"/> links or one batch of states.
/// </summary>
internal sealed class YouTubeRetentionStep(YouTubeLinkStore links, YouTubeSeenStore seen, YouTubeMuteStore mutes, YouTubeRetentionProgress progress)
    : IAddonHousekeepingStep
{
    public static readonly TimeSpan StateMaxAge = TimeSpan.FromDays(180);

    public static readonly TimeSpan RelinkMaxAge = TimeSpan.FromDays(30);

    public const int LinksPerCall = 50;

    public string Name => YouTubeNames.RetentionStep;

    public async Task<AddonHousekeepingResult> RunAsync(AddonHousekeepingContext context, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        var (after, linksDone) = progress.Take(context.Now);
        if (linksDone)
        {
            // Never in one transaction with links: an unlink locks the link first and the states after it.
            var states = await context.FeedStates!.DeleteOlderThanAsync(context.Now - StateMaxAge, IAddonFeedStates.MaxPageSize, cancellationToken).ConfigureAwait(false);
            var more = states == IAddonFeedStates.MaxPageSize;
            if (more)
                progress.Continue(context.Now, null, true);
            return new AddonHousekeepingResult(more, states);
        }

        var page = await links.ListAsync(after, cancellationToken).ConfigureAwait(false);
        var batch = page.Links.Take(LinksPerCall).ToList();
        var deleted = 0;
        foreach (var (userId, link) in batch)
        {
            if (link is not null)
                deleted += await RunLinkAsync(context, userId, link, cancellationToken).ConfigureAwait(false);
        }
        var isLast = batch.Count == page.Links.Count && page.NextAfterUserId is null;
        progress.Continue(context.Now, isLast ? null : batch[^1].UserId, isLast);
        return new AddonHousekeepingResult(true, deleted);
    }

    private async Task<int> RunLinkAsync(AddonHousekeepingContext context, Guid userId, YouTubeLink link, CancellationToken cancellationToken)
    {
        var deleted = await seen.PruneAsync(context.Store, userId, link.Id, context.Now - YouTubeSeenStore.MaxAge, cancellationToken).ConfigureAwait(false);
        if (link.State != YouTubeLink.NeedsRelink || link.NeedsRelinkSince is not { } since || since > context.Now - RelinkMaxAge)
            return deleted;
        deleted += await mutes.ClearAsync(context.Store, userId, link.Id, cancellationToken).ConfigureAwait(false);
        await links.ForgetChannelAsync(context.Store, userId, link.Id, cancellationToken).ConfigureAwait(false);
        return deleted;
    }
}
