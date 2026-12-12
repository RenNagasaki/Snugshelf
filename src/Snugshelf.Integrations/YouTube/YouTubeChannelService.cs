using System.Buffers.Binary;
using System.Collections.Concurrent;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Snugshelf.Core.Entities;
using Snugshelf.Core.Items;
using Snugshelf.Core.Libraries;
using Snugshelf.Core.Notifications;
using Snugshelf.Data;

namespace Snugshelf.Integrations.YouTube;

/// <summary>A YouTube library as its page needs it: the name and what the server can do for followers.</summary>
public sealed record YouTubeLibraryView(Guid LibraryId, string Name, bool HandlesSupported, bool ImportAvailable);

/// <summary>A followed channel. <see cref="FeedFailing"/>: the last feed fetches failed (404 or unreadable).</summary>
public sealed record YouTubeChannelView(string ChannelId, string Title, DateTimeOffset FollowedAt, DateTimeOffset? LastFetchedAt, bool FeedFailing);

/// <summary>Result of one follow input: the channel, or the code why it was not followed.</summary>
public sealed record YouTubeFollowResult(string Input, YouTubeChannelView? Channel, string? Code);

/// <summary>A video of a followed channel with the caller's state.</summary>
public sealed record YouTubeVideoView(
    string VideoId,
    string Title,
    string ChannelId,
    string ChannelTitle,
    DateTimeOffset PublishedAt,
    string? ThumbUrl,
    bool Unavailable,
    bool Watched,
    int? PositionSeconds);

/// <summary>A page of the feed, newest first; <see cref="NextBefore"/> <c>null</c> = last page.</summary>
public sealed record YouTubeFeedPage(IReadOnlyList<YouTubeVideoView> Items, string? NextBefore);

/// <summary>Body of <c>PUT .../videos/{videoId}/state</c>: <c>null</c> keeps a field.</summary>
public sealed record YouTubeVideoStateInput(bool? Watched = null, int? PositionSeconds = null);

/// <summary>
/// The per-user side of a YouTube library (D155 (i)): follows, the feed of followed channels, watched state and
/// position. Every call starts with <see cref="LibraryAsync"/>: the library must be a <c>youtube</c> library not being
/// deleted that the caller can see (admins every one), else 404 <c>library.not_found</c>. Videos are reachable only
/// through a channel the caller follows in that library.
/// </summary>
public sealed class YouTubeChannelService(
    IDbContextFactory<SnugshelfDbContext> contexts,
    YouTubeApi api,
    YouTubeFeedStore store,
    YouTubeSettingsService settings,
    TimeProvider time)
{
    public const int MaxInputsPerRequest = 100;

    public const int MaxFollowsPerLibrary = 2000;

    public const int DefaultLimit = 30;

    public const int MaxLimit = 100;

    public const int MaxPositionSeconds = 7 * 24 * 3600;

    private const int Parallelism = 4;

    private sealed record Resolved(Guid ChannelRowId, string ChannelId);

    public async Task<YouTubeResult<YouTubeLibraryView>> LibraryAsync(ItemViewer viewer, Guid libraryId, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(viewer);
        await using var db = await contexts.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        if (await NameAsync(db, viewer, libraryId, cancellationToken).ConfigureAwait(false) is not { } name)
            return LibraryMissing<YouTubeLibraryView>();
        var credentials = await settings.CredentialsAsync(cancellationToken).ConfigureAwait(false);
        return YouTubeResult<YouTubeLibraryView>.Ok(new YouTubeLibraryView(libraryId, name, credentials.ApiKey is not null, credentials.OAuthConfigured));
    }

    /// <summary>Whether the viewer may use the library (see the class summary).</summary>
    public async Task<bool> CanUseAsync(ItemViewer viewer, Guid libraryId, CancellationToken cancellationToken)
    {
        await using var db = await contexts.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        return await NameAsync(db, viewer, libraryId, cancellationToken).ConfigureAwait(false) is not null;
    }

    public async Task<YouTubeResult<IReadOnlyList<YouTubeChannelView>>> ListAsync(ItemViewer viewer, Guid libraryId, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(viewer);
        await using var db = await contexts.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        if (await NameAsync(db, viewer, libraryId, cancellationToken).ConfigureAwait(false) is null)
            return LibraryMissing<IReadOnlyList<YouTubeChannelView>>();
        var rows = await ChannelViews(db, viewer.UserId, libraryId).ToListAsync(cancellationToken).ConfigureAwait(false);
        return YouTubeResult<IReadOnlyList<YouTubeChannelView>>.Ok([.. rows.OrderBy(c => c.Title, StringComparer.CurrentCultureIgnoreCase).ThenBy(c => c.ChannelId, StringComparer.Ordinal)]);
    }

    /// <summary>
    /// Follows every input that resolves (channel URL or id; a handle only with the stored API key). A channel seen for
    /// the first time is fetched once to prove it exists and to store its current videos (they notify nobody).
    /// </summary>
    public async Task<YouTubeResult<IReadOnlyList<YouTubeFollowResult>>> FollowAsync(ItemViewer viewer, Guid libraryId, IReadOnlyList<string?>? inputs,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(viewer);
        if (inputs is null || inputs.Count == 0 || inputs.Count > MaxInputsPerRequest)
            return YouTubeResult<IReadOnlyList<YouTubeFollowResult>>.Fail(StatusCodes.Status400BadRequest, YouTubeErrors.ChannelInvalid,
                $"channels must hold 1 to {MaxInputsPerRequest} entries.");
        await using (var db = await contexts.CreateDbContextAsync(cancellationToken).ConfigureAwait(false))
        {
            if (await NameAsync(db, viewer, libraryId, cancellationToken).ConfigureAwait(false) is null)
                return LibraryMissing<IReadOnlyList<YouTubeFollowResult>>();
        }
        var apiKey = (await settings.CredentialsAsync(cancellationToken).ConfigureAwait(false)).ApiKey;
        var resolved = new ConcurrentDictionary<int, YouTubeResult<Resolved>>();
        await Parallel.ForEachAsync(Enumerable.Range(0, inputs.Count), new ParallelOptions { MaxDegreeOfParallelism = Parallelism, CancellationToken = cancellationToken },
            async (index, ct) => resolved[index] = await ResolveAsync(inputs[index], apiKey, ct).ConfigureAwait(false)).ConfigureAwait(false);

        var now = time.GetUtcNow();
        var results = new YouTubeFollowResult[inputs.Count];
        await using (var db = await contexts.CreateDbContextAsync(cancellationToken).ConfigureAwait(false))
        {
            var following = (await db.YouTubeFollows.Where(f => f.UserId == viewer.UserId && f.LibraryId == libraryId).Select(f => f.YouTubeChannelId)
                .ToListAsync(cancellationToken).ConfigureAwait(false)).ToHashSet();
            for (var i = 0; i < inputs.Count; i++)
            {
                var outcome = resolved[i];
                if (!outcome.IsOk)
                {
                    results[i] = new YouTubeFollowResult(inputs[i] ?? "", null, outcome.Code);
                    continue;
                }
                var row = outcome.Value!.ChannelRowId;
                if (!following.Contains(row))
                {
                    if (following.Count >= MaxFollowsPerLibrary)
                    {
                        results[i] = new YouTubeFollowResult(inputs[i] ?? "", null, YouTubeErrors.FollowLimit);
                        continue;
                    }
                    following.Add(row);
                    db.YouTubeFollows.Add(new YouTubeFollow { UserId = viewer.UserId, LibraryId = libraryId, YouTubeChannelId = row, CreatedAt = now });
                }
                results[i] = new YouTubeFollowResult(inputs[i] ?? "", null, null);
            }
            try
            {
                await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
            }
            catch (DbUpdateException)
            {
                // A parallel request of the same user followed one of them first; the rows are there either way.
            }
        }
        await using (var db = await contexts.CreateDbContextAsync(cancellationToken).ConfigureAwait(false))
        {
            var views = (await ChannelViews(db, viewer.UserId, libraryId).ToListAsync(cancellationToken).ConfigureAwait(false))
                .ToDictionary(c => c.ChannelId, StringComparer.Ordinal);
            for (var i = 0; i < inputs.Count; i++)
            {
                if (results[i].Code is null)
                    results[i] = results[i] with { Channel = views.GetValueOrDefault(resolved[i].Value!.ChannelId) };
            }
        }
        return YouTubeResult<IReadOnlyList<YouTubeFollowResult>>.Ok(results);
    }

    /// <summary>Ends a follow and deletes the caller's notifications of that channel's videos in this library.</summary>
    public async Task<YouTubeResult<bool>> UnfollowAsync(ItemViewer viewer, Guid libraryId, string channelId, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(viewer);
        await using var db = await contexts.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        if (await NameAsync(db, viewer, libraryId, cancellationToken).ConfigureAwait(false) is null)
            return LibraryMissing<bool>();
        var follow = await db.YouTubeFollows
            .Where(f => f.UserId == viewer.UserId && f.LibraryId == libraryId && db.YouTubeChannels.Any(c => c.Id == f.YouTubeChannelId && c.ChannelId == channelId))
            .SingleOrDefaultAsync(cancellationToken).ConfigureAwait(false);
        if (follow is null)
            return YouTubeResult<bool>.Fail(StatusCodes.Status404NotFound, YouTubeErrors.NotFollowing, "Not following this channel here.");
        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
        var keys = (await db.YouTubeVideos.Where(v => v.YouTubeChannelId == follow.YouTubeChannelId).Select(v => v.VideoId).ToListAsync(cancellationToken)
            .ConfigureAwait(false)).Select(YouTubeFeedStore.DedupeKey).ToList();
        foreach (var chunk in keys.Chunk(500))
        {
            await db.UserNotifications.Where(n => n.UserId == viewer.UserId && n.Kind == NotificationKinds.YouTubeVideo && n.TargetLibraryId == libraryId
                    && chunk.Contains(n.DedupeKey))
                .ExecuteDeleteAsync(cancellationToken).ConfigureAwait(false);
        }
        db.YouTubeFollows.Remove(follow);
        await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
        return YouTubeResult<bool>.Ok(true);
    }

    /// <summary>
    /// Videos of the channels the caller follows in the library (or of one of them with <paramref name="channelId"/>),
    /// newest first. <c>null</c> page = <paramref name="before"/> is not a cursor of this list.
    /// </summary>
    public async Task<YouTubeResult<YouTubeFeedPage>> FeedAsync(ItemViewer viewer, Guid libraryId, string? channelId, string? before, int limit,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(viewer);
        if (limit is < 1 or > MaxLimit)
            return YouTubeResult<YouTubeFeedPage>.Fail(StatusCodes.Status400BadRequest, YouTubeErrors.CursorInvalid, $"limit must be 1 to {MaxLimit}.");
        (DateTimeOffset At, Guid Id)? cursor = null;
        if (before is { Length: > 0 })
        {
            cursor = DecodeCursor(before);
            if (cursor is null)
                return YouTubeResult<YouTubeFeedPage>.Fail(StatusCodes.Status400BadRequest, YouTubeErrors.CursorInvalid, "before is not a cursor of this list.");
        }
        await using var db = await contexts.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        if (await NameAsync(db, viewer, libraryId, cancellationToken).ConfigureAwait(false) is null)
            return LibraryMissing<YouTubeFeedPage>();
        var videos = FollowedVideos(db, viewer.UserId, libraryId);
        if (channelId is not null)
            videos = videos.Where(v => db.YouTubeChannels.Any(c => c.Id == v.YouTubeChannelId && c.ChannelId == channelId));
        if (cursor is { } c)
        {
            var at = c.At;
            var id = c.Id;
            videos = videos.Where(v => v.PublishedAt < at || (v.PublishedAt == at && v.Id.CompareTo(id) < 0));
        }
        var rows = await videos.OrderByDescending(v => v.PublishedAt).ThenByDescending(v => v.Id).Take(limit + 1).ToListAsync(cancellationToken).ConfigureAwait(false);
        string? next = null;
        if (rows.Count > limit)
        {
            rows.RemoveAt(limit);
            next = EncodeCursor(rows[^1].PublishedAt, rows[^1].Id);
        }
        return YouTubeResult<YouTubeFeedPage>.Ok(new YouTubeFeedPage(await ViewsAsync(db, viewer.UserId, rows, cancellationToken).ConfigureAwait(false), next));
    }

    public async Task<YouTubeResult<YouTubeVideoView>> VideoAsync(ItemViewer viewer, Guid libraryId, string videoId, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(viewer);
        await using var db = await contexts.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        if (await NameAsync(db, viewer, libraryId, cancellationToken).ConfigureAwait(false) is null)
            return LibraryMissing<YouTubeVideoView>();
        var row = await FollowedVideos(db, viewer.UserId, libraryId).SingleOrDefaultAsync(v => v.VideoId == videoId, cancellationToken).ConfigureAwait(false);
        return row is null ? VideoMissing() : YouTubeResult<YouTubeVideoView>.Ok((await ViewsAsync(db, viewer.UserId, [row], cancellationToken).ConfigureAwait(false))[0]);
    }

    /// <summary>Sets watched (now or cleared) and the position; the state is per user and video, not per library.</summary>
    public async Task<YouTubeResult<YouTubeVideoView>> SetStateAsync(ItemViewer viewer, Guid libraryId, string videoId, YouTubeVideoStateInput? input,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(viewer);
        if (input is null || (input.Watched is null && input.PositionSeconds is null)
            || input.PositionSeconds is < 0 or > MaxPositionSeconds)
            return YouTubeResult<YouTubeVideoView>.Fail(StatusCodes.Status400BadRequest, YouTubeErrors.StateInvalid,
                $"Send watched and/or positionSeconds (0 to {MaxPositionSeconds}).");
        for (var attempt = 0; ; attempt++)
        {
            await using var db = await contexts.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
            if (await NameAsync(db, viewer, libraryId, cancellationToken).ConfigureAwait(false) is null)
                return LibraryMissing<YouTubeVideoView>();
            var video = await FollowedVideos(db, viewer.UserId, libraryId).SingleOrDefaultAsync(v => v.VideoId == videoId, cancellationToken).ConfigureAwait(false);
            if (video is null)
                return VideoMissing();
            var state = await db.YouTubeVideoStates.SingleOrDefaultAsync(s => s.UserId == viewer.UserId && s.VideoId == videoId, cancellationToken)
                .ConfigureAwait(false);
            if (state is null)
            {
                state = new YouTubeVideoState { UserId = viewer.UserId, VideoId = videoId };
                db.YouTubeVideoStates.Add(state);
            }
            if (input.Watched is { } watched)
                state.WatchedAt = watched ? state.WatchedAt ?? time.GetUtcNow() : null;
            if (input.PositionSeconds is { } position)
                state.PositionSeconds = position;
            try
            {
                await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
            }
            catch (DbUpdateException) when (attempt == 0)
            {
                continue;
            }
            return YouTubeResult<YouTubeVideoView>.Ok((await ViewsAsync(db, viewer.UserId, [video], cancellationToken).ConfigureAwait(false))[0]);
        }
    }

    /// <summary>The embedded player said the video is removed or private; the feed lists it as unavailable for everyone.</summary>
    public async Task<YouTubeResult<bool>> MarkUnavailableAsync(ItemViewer viewer, Guid libraryId, string videoId, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(viewer);
        await using var db = await contexts.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        if (await NameAsync(db, viewer, libraryId, cancellationToken).ConfigureAwait(false) is null)
            return LibraryMissing<bool>();
        var changed = await FollowedVideos(db, viewer.UserId, libraryId).Where(v => v.VideoId == videoId).Select(v => v.Id).ToListAsync(cancellationToken)
            .ConfigureAwait(false);
        if (changed.Count == 0)
            return YouTubeResult<bool>.Fail(StatusCodes.Status404NotFound, YouTubeErrors.VideoNotFound, "Video not found.");
        await db.YouTubeVideos.Where(v => changed.Contains(v.Id)).ExecuteUpdateAsync(u => u.SetProperty(v => v.Unavailable, true), cancellationToken)
            .ConfigureAwait(false);
        return YouTubeResult<bool>.Ok(true);
    }

    private async Task<YouTubeResult<Resolved>> ResolveAsync(string? input, string? apiKey, CancellationToken cancellationToken)
    {
        string channelId;
        string? titleHint = null;
        switch (YouTubeChannelInput.Parse(input))
        {
            case null:
                return YouTubeResult<Resolved>.Fail(StatusCodes.Status400BadRequest, YouTubeErrors.ChannelInvalid, "Not a channel URL, channel id or handle.");
            case YouTubeChannelRef.Id id:
                channelId = id.ChannelId;
                break;
            case YouTubeChannelRef.Handle handle:
                if (apiKey is null)
                    return YouTubeResult<Resolved>.Fail(StatusCodes.Status400BadRequest, YouTubeErrors.HandleNeedsKey,
                        "Handles need a YouTube Data API key on the server; use the channel URL with /channel/UC... instead.");
                var found = await api.ChannelForHandleAsync(handle.Name, apiKey, cancellationToken).ConfigureAwait(false);
                if (!found.IsOk)
                    return YouTubeResult<Resolved>.Fail(found.Status, found.Code!, found.Message!);
                channelId = found.Value!.ChannelId;
                titleHint = found.Value.Title;
                break;
            default:
                throw new InvalidOperationException("Unknown channel reference.");
        }
        await using (var db = await contexts.CreateDbContextAsync(cancellationToken).ConfigureAwait(false))
        {
            var existing = await db.YouTubeChannels.Where(c => c.ChannelId == channelId).Select(c => (Guid?)c.Id).SingleOrDefaultAsync(cancellationToken)
                .ConfigureAwait(false);
            if (existing is { } row)
                return YouTubeResult<Resolved>.Ok(new Resolved(row, channelId));
        }
        var fetch = await api.FetchFeedAsync(channelId, null, null, cancellationToken).ConfigureAwait(false);
        return fetch.Status switch
        {
            YouTubeFeedStatus.Ok => YouTubeResult<Resolved>.Ok(new Resolved(await store.AddChannelAsync(channelId, titleHint, fetch, cancellationToken).ConfigureAwait(false), channelId)),
            YouTubeFeedStatus.NotFound => YouTubeResult<Resolved>.Fail(StatusCodes.Status404NotFound, YouTubeErrors.ChannelNotFound, $"YouTube knows no channel {channelId}."),
            _ => YouTubeResult<Resolved>.Fail(StatusCodes.Status502BadGateway, YouTubeErrors.Unreachable, "The channel feed could not be read."),
        };
    }

    private static IQueryable<YouTubeVideo> FollowedVideos(SnugshelfDbContext db, Guid userId, Guid libraryId) =>
        db.YouTubeVideos.AsNoTracking().Where(v => db.YouTubeFollows.Any(f => f.UserId == userId && f.LibraryId == libraryId && f.YouTubeChannelId == v.YouTubeChannelId));

    private static IQueryable<YouTubeChannelView> ChannelViews(SnugshelfDbContext db, Guid userId, Guid libraryId) =>
        from f in db.YouTubeFollows.AsNoTracking()
        join c in db.YouTubeChannels.AsNoTracking() on f.YouTubeChannelId equals c.Id
        where f.UserId == userId && f.LibraryId == libraryId
        select new YouTubeChannelView(c.ChannelId, c.Title, f.CreatedAt, c.LastFetchedAt, c.FailedRuns >= YouTubeFeedStore.FailuresForNotice);

    private static async Task<IReadOnlyList<YouTubeVideoView>> ViewsAsync(SnugshelfDbContext db, Guid userId, IReadOnlyList<YouTubeVideo> rows,
        CancellationToken cancellationToken)
    {
        if (rows.Count == 0)
            return [];
        var channelIds = rows.Select(r => r.YouTubeChannelId).Distinct().ToList();
        var channels = await db.YouTubeChannels.AsNoTracking().Where(c => channelIds.Contains(c.Id)).ToDictionaryAsync(c => c.Id, cancellationToken)
            .ConfigureAwait(false);
        var videoIds = rows.Select(r => r.VideoId).ToList();
        var states = await db.YouTubeVideoStates.AsNoTracking().Where(s => s.UserId == userId && videoIds.Contains(s.VideoId))
            .ToDictionaryAsync(s => s.VideoId, StringComparer.Ordinal, cancellationToken).ConfigureAwait(false);
        return [.. rows.Select(r =>
        {
            var channel = channels[r.YouTubeChannelId];
            var state = states.GetValueOrDefault(r.VideoId);
            return new YouTubeVideoView(r.VideoId, r.Title, channel.ChannelId, channel.Title, r.PublishedAt, r.ThumbUrl, r.Unavailable,
                state?.WatchedAt is not null, state?.PositionSeconds);
        })];
    }

    private static async Task<string?> NameAsync(SnugshelfDbContext db, ItemViewer viewer, Guid libraryId, CancellationToken cancellationToken)
    {
        if (!viewer.IsAdmin && !viewer.LibraryIds.Contains(libraryId))
            return null;
        return await db.Libraries.AsNoTracking().Where(l => l.Id == libraryId && l.Type == LibraryTypeNames.YouTube && l.DeletingAt == null)
            .Select(l => l.Name).SingleOrDefaultAsync(cancellationToken).ConfigureAwait(false);
    }

    private static YouTubeResult<T> LibraryMissing<T>() =>
        YouTubeResult<T>.Fail(StatusCodes.Status404NotFound, YouTubeErrors.LibraryNotFound, "YouTube library not found.");

    private static YouTubeResult<YouTubeVideoView> VideoMissing() =>
        YouTubeResult<YouTubeVideoView>.Fail(StatusCodes.Status404NotFound, YouTubeErrors.VideoNotFound, "Video not found.");

    private static string EncodeCursor(DateTimeOffset at, Guid id)
    {
        var bytes = new byte[24];
        BinaryPrimitives.WriteInt64BigEndian(bytes, at.UtcTicks);
        id.TryWriteBytes(bytes.AsSpan(8));
        return Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');
    }

    private static (DateTimeOffset At, Guid Id)? DecodeCursor(string text)
    {
        if (text.Length != 32)
            return null;
        try
        {
            var bytes = Convert.FromBase64String(text.Replace('-', '+').Replace('_', '/'));
            var ticks = BinaryPrimitives.ReadInt64BigEndian(bytes);
            if (bytes.Length != 24 || ticks < DateTimeOffset.MinValue.UtcTicks || ticks > DateTimeOffset.MaxValue.UtcTicks)
                return null;
            return (new DateTimeOffset(ticks, TimeSpan.Zero), new Guid(bytes.AsSpan(8)));
        }
        catch (FormatException)
        {
            return null;
        }
    }
}
