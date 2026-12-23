using System.Buffers.Binary;
using System.Text.Json;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Snugshelf.Addons.Abstractions.Feeds;
using Snugshelf.Core.Entities;
using Snugshelf.Core.Feeds;
using Snugshelf.Core.Items;
using Snugshelf.Core.Jobs;
using Snugshelf.Core.Problems;
using Snugshelf.Data;
using Snugshelf.Integrations.Feeds.Registries;

namespace Snugshelf.Integrations.Feeds.Follows;

/// <summary>
/// The caller's side of feed libraries (decision 14, API part): follows per library, the entries of the followed sources,
/// the watched state and position per entry and the play target. Every call needs the library visible to the caller
/// (<see cref="ItemViewer.LibraryIds"/>, admins every library, never one being deleted; else 404 <c>library.not_found</c>), and
/// an entry needs its source followed by the caller in such a library (else 404 <c>feed.not_found</c>). Never reads items.
/// </summary>
public interface IFeedFollowService
{
    Task<FeedResult<FeedFollowList>> ListFollowsAsync(ItemViewer viewer, Guid libraryId, CancellationToken cancellationToken);

    /// <summary>
    /// Resolves <see cref="FeedFollowInput.Input"/> through the available sources serving the library's type (only
    /// <see cref="FeedFollowInput.Source"/> when given) in registry order, the first found feed wins; upserts its
    /// <c>FeedSource</c> and the follow and enqueues <c>feed-fetch</c> for a newly created source.
    /// </summary>
    Task<FeedResult<FeedFollowed>> FollowAsync(ItemViewer viewer, Guid libraryId, FeedFollowInput? input, string language, CancellationToken cancellationToken);

    Task<FeedResult<bool>> UnfollowAsync(ItemViewer viewer, Guid libraryId, Guid followId, CancellationToken cancellationToken);

    /// <summary>Available entries of the caller's followed sources of the library, newest first, <see cref="FeedFollowService.PageSize"/> per page.</summary>
    Task<FeedResult<FeedEntryPage>> ListEntriesAsync(ItemViewer viewer, Guid libraryId, string? cursor, CancellationToken cancellationToken);

    /// <summary>One entry with the caller's state, also when it is unavailable.</summary>
    Task<FeedResult<FeedEntryView>> GetEntryAsync(ItemViewer viewer, Guid entryId, CancellationToken cancellationToken);

    Task<FeedResult<FeedEntryStateView>> SetStateAsync(ItemViewer viewer, Guid entryId, FeedEntryStateInput? input, CancellationToken cancellationToken);

    /// <summary>
    /// The engine and parameters the entry's source names: 404 for an unavailable entry or a gone target, 409
    /// <c>feature.unavailable</c> while its addon is not available, 502 <c>feed.source_failed</c> on a failed call.
    /// </summary>
    Task<FeedResult<FeedPlayTargetView>> GetPlayTargetAsync(ItemViewer viewer, Guid entryId, CancellationToken cancellationToken);
}

public sealed class FeedFollowService(
    IDbContextFactory<SnugshelfDbContext> contexts,
    IFeedSourceRegistry registry,
    IFeedSourceSnapshots snapshots,
    IFeedSources sources,
    IJobScheduler scheduler,
    TimeProvider time) : IFeedFollowService
{
    public const int MaxInputLength = 2048;

    public const int MaxPositionSeconds = 7 * 24 * 3600;

    public const int PageSize = 50;

    public async Task<FeedResult<FeedFollowList>> ListFollowsAsync(ItemViewer viewer, Guid libraryId, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(viewer);
        await using var db = await contexts.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        if (await LibraryTypeAsync(db, viewer, libraryId, cancellationToken).ConfigureAwait(false) is null)
            return LibraryMissing<FeedFollowList>();
        var rows = await (
                from f in db.FeedFollows.AsNoTracking()
                join s in db.FeedSources.AsNoTracking() on f.FeedSourceId equals s.Id
                where f.UserId == viewer.UserId && f.LibraryId == libraryId
                select new { Follow = f, Source = s })
            .ToListAsync(cancellationToken).ConfigureAwait(false);
        var snapshot = await snapshots.TakeAsync(cancellationToken).ConfigureAwait(false);
        return FeedResult<FeedFollowList>.Ok(new FeedFollowList([
            .. rows.Select(r => View(r.Follow, r.Source, IsAvailable(snapshot, r.Source.AddonId)))
                .OrderBy(v => v.Title, StringComparer.OrdinalIgnoreCase).ThenBy(v => v.Id),
        ]));
    }

    public async Task<FeedResult<FeedFollowed>> FollowAsync(ItemViewer viewer, Guid libraryId, FeedFollowInput? input, string language,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(viewer);
        ArgumentNullException.ThrowIfNull(language);
        string? type;
        await using (var db = await contexts.CreateDbContextAsync(cancellationToken).ConfigureAwait(false))
            type = await LibraryTypeAsync(db, viewer, libraryId, cancellationToken).ConfigureAwait(false);
        if (type is null)
            return LibraryMissing<FeedFollowed>();
        if (!IsValidInput(input?.Input))
            return FeedResult<FeedFollowed>.Fail(StatusCodes.Status400BadRequest, FeedErrors.InputInvalid,
                $"Send input with 1 to {MaxInputLength} characters without control characters.",
                ProblemText.Of("problems.feed.input_invalid.length", ("max", MaxInputLength)));

        var snapshot = await snapshots.TakeAsync(cancellationToken).ConfigureAwait(false);
        var candidates = registry.ForLibraryType(type, snapshot).Where(c => input!.Source is null || c.AddonId == input.Source).ToList();
        if (candidates.Count == 0)
            return FeedResult<FeedFollowed>.Fail(StatusCodes.Status409Conflict, FeedErrors.FeatureUnavailable, "No available feed source serves this library.",
                ProblemText.Of("problems.feature.unavailable.feeds_library"));

        var query = new FeedResolveQuery(input!.Input!, viewer.UserId, language);
        string? invalid = null;
        var failed = false;
        foreach (var candidate in candidates)
        {
            if (sources.For(candidate.AddonId) is not { } source)
                continue;
            FeedResolution resolution;
            try
            {
                resolution = await source.ResolveAsync(query, cancellationToken).ConfigureAwait(false);
            }
            catch (FeedSourceFailedException)
            {
                failed = true;
                continue;
            }
            if (resolution.Status == FeedResolutionStatus.Found)
                return await UpsertAsync(viewer.UserId, libraryId, candidate.AddonId, resolution, cancellationToken).ConfigureAwait(false);
            if (resolution.Status == FeedResolutionStatus.Invalid)
                invalid ??= resolution.Code;
        }

        if (failed)
            return SourceFailed<FeedFollowed>();
        if (invalid is not null)
            return FeedResult<FeedFollowed>.FailFromSource(StatusCodes.Status400BadRequest, FeedErrors.InputInvalid, "The feed source refused the input.",
                ProblemText.Of("problems.feed.input_invalid"), invalid);
        return FeedResult<FeedFollowed>.Fail(StatusCodes.Status404NotFound, FeedErrors.NotFound, "No feed source found a feed for the input.",
            ProblemText.Of("problems.feed.not_found.no_feed"));
    }

    public async Task<FeedResult<bool>> UnfollowAsync(ItemViewer viewer, Guid libraryId, Guid followId, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(viewer);
        await using var db = await contexts.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        if (await LibraryTypeAsync(db, viewer, libraryId, cancellationToken).ConfigureAwait(false) is null)
            return LibraryMissing<bool>();
        var deleted = await db.FeedFollows.Where(f => f.Id == followId && f.UserId == viewer.UserId && f.LibraryId == libraryId)
            .ExecuteDeleteAsync(cancellationToken).ConfigureAwait(false);
        return deleted == 0
            ? FeedResult<bool>.Fail(StatusCodes.Status404NotFound, FeedErrors.NotFound, "Follow not found.", ProblemText.Of("problems.feed.not_found.follow"))
            : FeedResult<bool>.Ok(true);
    }

    public async Task<FeedResult<FeedEntryPage>> ListEntriesAsync(ItemViewer viewer, Guid libraryId, string? cursor, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(viewer);
        (DateTimeOffset At, Guid Id)? after = null;
        if (cursor is not null)
        {
            if (DecodeCursor(cursor) is not { } decoded)
                return FeedResult<FeedEntryPage>.Fail(StatusCodes.Status400BadRequest, FeedErrors.RequestInvalid, "cursor is not a cursor of this list.",
                    ProblemText.Of("problems.request.invalid.feeds_cursor"));
            after = decoded;
        }
        await using var db = await contexts.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        if (await LibraryTypeAsync(db, viewer, libraryId, cancellationToken).ConfigureAwait(false) is null)
            return LibraryMissing<FeedEntryPage>();

        var followed = db.FeedFollows.Where(f => f.UserId == viewer.UserId && f.LibraryId == libraryId).Select(f => f.FeedSourceId);
        var query = db.FeedEntries.AsNoTracking().Where(e => followed.Contains(e.FeedSourceId) && e.UnavailableAt == null);
        if (after is { } last)
            query = query.Where(e => e.PublishedAt < last.At || (e.PublishedAt == last.At && e.Id.CompareTo(last.Id) < 0));
        var rows = await query.OrderByDescending(e => e.PublishedAt).ThenByDescending(e => e.Id).Take(PageSize + 1)
            .ToListAsync(cancellationToken).ConfigureAwait(false);
        var page = rows.Take(PageSize).ToList();
        var views = await ViewsAsync(db, viewer.UserId, page, cancellationToken).ConfigureAwait(false);
        var next = rows.Count > PageSize ? EncodeCursor(page[^1].PublishedAt, page[^1].Id) : null;
        return FeedResult<FeedEntryPage>.Ok(new FeedEntryPage(views, next));
    }

    public async Task<FeedResult<FeedEntryView>> GetEntryAsync(ItemViewer viewer, Guid entryId, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(viewer);
        await using var db = await contexts.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        if (await VisibleEntryAsync(db, viewer, entryId, cancellationToken).ConfigureAwait(false) is not { } visible)
            return EntryMissing<FeedEntryView>();
        return FeedResult<FeedEntryView>.Ok((await ViewsAsync(db, viewer.UserId, [visible.Entry], cancellationToken).ConfigureAwait(false))[0]);
    }

    public async Task<FeedResult<FeedEntryStateView>> SetStateAsync(ItemViewer viewer, Guid entryId, FeedEntryStateInput? input,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(viewer);
        if (input is null || (input.Watched is null && input.PositionSeconds is null) || input.PositionSeconds is < 0 or > MaxPositionSeconds)
            return FeedResult<FeedEntryStateView>.Fail(StatusCodes.Status400BadRequest, FeedErrors.RequestInvalid,
                $"Send watched and/or positionSeconds (0 to {MaxPositionSeconds}).",
                ProblemText.Of("problems.request.invalid.feeds_state", ("max", MaxPositionSeconds)));
        for (var attempt = 0; ; attempt++)
        {
            await using var db = await contexts.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
            if (await VisibleEntryAsync(db, viewer, entryId, cancellationToken).ConfigureAwait(false) is not { } visible)
                return EntryMissing<FeedEntryStateView>();
            var kind = visible.Source.AddonId;
            var externalId = visible.Entry.ExternalId;
            var state = await db.FeedEntryStates
                .SingleOrDefaultAsync(s => s.UserId == viewer.UserId && s.SourceKind == kind && s.ExternalId == externalId, cancellationToken)
                .ConfigureAwait(false);
            var now = time.GetUtcNow();
            if (state is null)
            {
                state = new FeedEntryState { UserId = viewer.UserId, SourceKind = kind, ExternalId = externalId };
                db.FeedEntryStates.Add(state);
            }
            if (input.Watched is { } watched)
                state.WatchedAt = watched ? state.WatchedAt ?? now : null;
            if (input.PositionSeconds is { } position)
                state.PositionSeconds = position;
            state.UpdatedAt = now;
            try
            {
                await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
            }
            catch (DbUpdateException) when (attempt == 0)
            {
                continue;
            }
            return FeedResult<FeedEntryStateView>.Ok(new FeedEntryStateView(entryId, state.WatchedAt is not null, state.PositionSeconds));
        }
    }

    public async Task<FeedResult<FeedPlayTargetView>> GetPlayTargetAsync(ItemViewer viewer, Guid entryId, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(viewer);
        VisibleEntry? visible;
        await using (var db = await contexts.CreateDbContextAsync(cancellationToken).ConfigureAwait(false))
            visible = await VisibleEntryAsync(db, viewer, entryId, cancellationToken).ConfigureAwait(false);
        if (visible is null || visible.Entry.UnavailableAt is not null)
            return EntryMissing<FeedPlayTargetView>();
        var addonId = visible.Source.AddonId;
        var snapshot = await snapshots.TakeAsync(cancellationToken).ConfigureAwait(false);
        if (!IsAvailable(snapshot, addonId) || sources.For(addonId) is not { } source)
            return FeedResult<FeedPlayTargetView>.Fail(StatusCodes.Status409Conflict, FeedErrors.FeatureUnavailable, "The feed source of this entry is not available.",
                ProblemText.Of("problems.feature.unavailable.feeds_entry"));
        FeedPlayTarget? target;
        try
        {
            target = await source.GetPlayTargetAsync(new FeedPlayQuery(visible.Source.ExternalId, visible.Entry.ExternalId, viewer.UserId), cancellationToken)
                .ConfigureAwait(false);
        }
        catch (FeedSourceFailedException)
        {
            return SourceFailed<FeedPlayTargetView>();
        }
        if (target is null)
            return FeedResult<FeedPlayTargetView>.Fail(StatusCodes.Status404NotFound, FeedErrors.NotFound, "The feed source no longer plays this entry.",
                ProblemText.Of("problems.feed.not_found.play_gone"));
        using var parameters = JsonDocument.Parse(target.ParametersJson);
        return FeedResult<FeedPlayTargetView>.Ok(new FeedPlayTargetView(entryId, target.Engine, parameters.RootElement.Clone()));
    }

    internal static bool IsValidInput(string? input) =>
        !string.IsNullOrEmpty(input) && input.Length <= MaxInputLength && !input.Any(char.IsControl);

    /// <summary>Cursor = publication time (UTC ticks) and entry id of the last entry of the previous page.</summary>
    internal static string EncodeCursor(DateTimeOffset at, Guid id)
    {
        var bytes = new byte[24];
        BinaryPrimitives.WriteInt64BigEndian(bytes, at.UtcTicks);
        id.TryWriteBytes(bytes.AsSpan(8));
        return Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');
    }

    internal static (DateTimeOffset At, Guid Id)? DecodeCursor(string text)
    {
        if (text.Length != 32)
            return null;
        try
        {
            var bytes = Convert.FromBase64String(text.Replace('-', '+').Replace('_', '/'));
            if (bytes.Length != 24)
                return null;
            var ticks = BinaryPrimitives.ReadInt64BigEndian(bytes);
            if (ticks < DateTimeOffset.MinValue.UtcTicks || ticks > DateTimeOffset.MaxValue.UtcTicks)
                return null;
            return (new DateTimeOffset(ticks, TimeSpan.Zero), new Guid(bytes.AsSpan(8)));
        }
        catch (FormatException)
        {
            return null;
        }
    }

    private async Task<FeedResult<FeedFollowed>> UpsertAsync(Guid userId, Guid libraryId, string addonId, FeedResolution resolution,
        CancellationToken cancellationToken)
    {
        var externalId = resolution.ExternalId!;
        // One retry: a parallel follow created the source first (unique index), or retention removed it in between (foreign key).
        for (var attempt = 0; ; attempt++)
        {
            await using var db = await contexts.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
            var source = await db.FeedSources.SingleOrDefaultAsync(s => s.AddonId == addonId && s.ExternalId == externalId, cancellationToken)
                .ConfigureAwait(false);
            var sourceCreated = source is null;
            if (source is null)
            {
                source = new FeedSource { AddonId = addonId, ExternalId = externalId, Title = resolution.Title!, ThumbnailUrl = resolution.ThumbnailUrl };
                db.FeedSources.Add(source);
            }
            else
            {
                source.Title = resolution.Title!;
                source.ThumbnailUrl = resolution.ThumbnailUrl;
            }
            var sourceId = source.Id;
            var follow = sourceCreated
                ? null
                : await db.FeedFollows.SingleOrDefaultAsync(f => f.UserId == userId && f.LibraryId == libraryId && f.FeedSourceId == sourceId, cancellationToken)
                    .ConfigureAwait(false);
            var followCreated = follow is null;
            if (follow is null)
            {
                follow = new FeedFollow { UserId = userId, LibraryId = libraryId, FeedSourceId = sourceId, CreatedAt = time.GetUtcNow() };
                db.FeedFollows.Add(follow);
            }
            try
            {
                await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
            }
            catch (DbUpdateException) when (attempt == 0)
            {
                continue;
            }
            if (sourceCreated)
                await scheduler.EnqueueAsync(FeedFetchJobParameters.For(sourceId), cancellationToken).ConfigureAwait(false);
            return FeedResult<FeedFollowed>.Ok(new FeedFollowed(View(follow, source, available: true), followCreated),
                followCreated ? StatusCodes.Status201Created : StatusCodes.Status200OK);
        }
    }

    private static async Task<string?> LibraryTypeAsync(SnugshelfDbContext db, ItemViewer viewer, Guid libraryId, CancellationToken cancellationToken)
    {
        if (!viewer.IsAdmin && !viewer.LibraryIds.Contains(libraryId))
            return null;
        return await db.Libraries.AsNoTracking().Where(l => l.Id == libraryId && l.DeletingAt == null).Select(l => l.Type)
            .SingleOrDefaultAsync(cancellationToken).ConfigureAwait(false);
    }

    private static async Task<VisibleEntry?> VisibleEntryAsync(SnugshelfDbContext db, ItemViewer viewer, Guid entryId, CancellationToken cancellationToken)
    {
        var admin = viewer.IsAdmin;
        var libraries = viewer.LibraryIds.ToList();
        var userId = viewer.UserId;
        var row = await (
                from e in db.FeedEntries.AsNoTracking()
                join s in db.FeedSources.AsNoTracking() on e.FeedSourceId equals s.Id
                where e.Id == entryId && db.FeedFollows.Any(f => f.UserId == userId && f.FeedSourceId == e.FeedSourceId
                    && (admin || libraries.Contains(f.LibraryId))
                    && db.Libraries.Any(l => l.Id == f.LibraryId && l.DeletingAt == null))
                select new { Entry = e, Source = s })
            .SingleOrDefaultAsync(cancellationToken).ConfigureAwait(false);
        return row is null ? null : new VisibleEntry(row.Entry, row.Source);
    }

    private static async Task<List<FeedEntryView>> ViewsAsync(SnugshelfDbContext db, Guid userId, IReadOnlyList<FeedEntry> entries,
        CancellationToken cancellationToken)
    {
        if (entries.Count == 0)
            return [];
        var sourceIds = entries.Select(e => e.FeedSourceId).Distinct().ToList();
        var feedSources = await db.FeedSources.AsNoTracking().Where(s => sourceIds.Contains(s.Id))
            .ToDictionaryAsync(s => s.Id, cancellationToken).ConfigureAwait(false);
        var externalIds = entries.Select(e => e.ExternalId).Distinct().ToList();
        var states = (await db.FeedEntryStates.AsNoTracking().Where(s => s.UserId == userId && externalIds.Contains(s.ExternalId))
                .ToListAsync(cancellationToken).ConfigureAwait(false))
            .ToDictionary(s => (s.SourceKind, s.ExternalId));
        return
        [
            .. entries.Select(e =>
            {
                var source = feedSources[e.FeedSourceId];
                var state = states.GetValueOrDefault((source.AddonId, e.ExternalId));
                return new FeedEntryView(e.Id, e.FeedSourceId, source.AddonId, source.Title, e.Title, e.PublishedAt, e.ThumbnailUrl,
                    e.UnavailableAt is null, state?.WatchedAt is not null, state?.PositionSeconds);
            }),
        ];
    }

    private bool IsAvailable(FeedSourceSnapshot snapshot, string addonId) => registry.AvailableFor(snapshot, addonId) is not null;

    private static FeedFollowView View(FeedFollow follow, FeedSource source, bool available) =>
        new(follow.Id, follow.LibraryId, source.Id, source.AddonId, source.Title, source.ThumbnailUrl, available, follow.CreatedAt);

    private static FeedResult<T> LibraryMissing<T>() =>
        FeedResult<T>.Fail(StatusCodes.Status404NotFound, FeedErrors.LibraryNotFound, "Library not found.");

    private static FeedResult<T> EntryMissing<T>() =>
        FeedResult<T>.Fail(StatusCodes.Status404NotFound, FeedErrors.NotFound, "Feed entry not found.");

    private static FeedResult<T> SourceFailed<T>() =>
        FeedResult<T>.Fail(StatusCodes.Status502BadGateway, FeedErrors.SourceFailed, "The feed source failed.");

    private sealed record VisibleEntry(FeedEntry Entry, FeedSource Source);
}
