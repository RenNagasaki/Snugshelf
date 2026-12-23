using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Snugshelf.Core.Data;
using Snugshelf.Core.Entities;
using Snugshelf.Core.Items;
using Snugshelf.Core.Items.Kinds;
using Snugshelf.Core.LiveTv;
using Snugshelf.Core.Problems;
using Snugshelf.Data;
using Snugshelf.Data.LiveTv;
using Snugshelf.Streaming.LiveTv.Schedule.Audience;

namespace Snugshelf.Streaming.LiveTv.Schedule.Api;

/// <summary>
/// <see cref="IFillerPresets"/>: validation per role, the tag only through <see cref="ClipTags.Normalize"/>, the clip library
/// a <c>clips</c> library the owner can access (an unchanged one is exempt, decision N-MAJ-1), no role change while a
/// channel uses the preset (decision GAP-11). Writes take <c>channel:{id}</c> of every channel using the preset, set
/// <c>RatingStale</c> on them in the same transaction (a delete also raises their <c>ScheduleVersion</c>, the cascade
/// changes their schedule view), then publish the audience change and request <c>RebuildFrom(now)</c>. When channels
/// keep starting to use the preset while its channels are being locked, the write answers 409
/// <c>filler_preset.version_conflict</c> instead of going on without them.
/// </summary>
public sealed partial class FillerPresetService(
    IDbContextFactory<SnugshelfDbContext> contexts,
    IJobLock locks,
    ChannelAudienceLoader audiences,
    ChannelEvents events,
    IChannelScheduleRequests requests,
    IItemVisibilityCache visibility,
    IItemKinds kinds,
    TimeProvider time,
    ILogger<FillerPresetService> logger) : IFillerPresets
{
    public const int MinIntervalMinutes = 5;

    public const int MaxIntervalMinutes = 120;

    public const int MinClipCount = 1;

    public const int MaxClipCount = 10;

    public const int MaxSpacingMinutes = 120;

    public const int DefaultSpacingMinutes = 8;

    private const int ChunkSize = 500;

    private const int LockRounds = 5;

    public async Task<IReadOnlyList<FillerPresetView>> ListAsync(ItemViewer viewer, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(viewer);
        await using var db = await contexts.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        var presets = db.FillerPresets.AsNoTracking();
        if (!viewer.IsAdmin)
            presets = presets.Where(p => p.OwnerUserId == viewer.UserId);
        var rows = await presets.ToListAsync(cancellationToken).ConfigureAwait(false);
        return [.. rows.OrderBy(p => p.Name, StringComparer.OrdinalIgnoreCase).ThenBy(p => p.Id).Select(p => View(viewer, p))];
    }

    public async Task<LiveTvResult<FillerPresetView>> GetAsync(ItemViewer viewer, Guid presetId, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(viewer);
        await using var db = await contexts.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        var preset = await db.FillerPresets.AsNoTracking().SingleOrDefaultAsync(p => p.Id == presetId, cancellationToken).ConfigureAwait(false);
        return preset is null || !CanEdit(viewer, preset) ? NotFound<FillerPresetView>() : LiveTvResult<FillerPresetView>.Ok(View(viewer, preset));
    }

    public async Task<LiveTvResult<FillerPresetView>> CreateAsync(ItemViewer viewer, FillerPresetInput input, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(viewer);
        ArgumentNullException.ThrowIfNull(input);
        await using var db = await contexts.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        if (!await CreatorRights.CanCreateAsync(db, viewer.UserId, viewer.IsAdmin, cancellationToken).ConfigureAwait(false))
            return LiveTvResult<FillerPresetView>.Fail(StatusCodes.Status403Forbidden, LiveTvErrors.CreateForbidden, "You may not create filler presets.",
                ProblemText.Of("problems.channel.create_forbidden.filler_preset"));
        var now = time.GetUtcNow();
        var preset = new FillerPreset { OwnerUserId = viewer.UserId, CreatedAt = now, UpdatedAt = now };
        if (await ApplyAsync(db, preset, input, viewer, isNew: true, cancellationToken).ConfigureAwait(false) is { } invalid)
            return Invalid<FillerPresetView>(invalid);
        db.FillerPresets.Add(preset);
        await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        return LiveTvResult<FillerPresetView>.Ok(View(viewer, preset), StatusCodes.Status201Created);
    }

    public async Task<LiveTvResult<FillerPresetView>> ReplaceAsync(ItemViewer viewer, Guid presetId, FillerPresetInput input, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(viewer);
        ArgumentNullException.ThrowIfNull(input);
        if (await FindAsync(viewer, presetId, cancellationToken).ConfigureAwait(false) is { } missing)
            return missing.Cast<FillerPresetView>();
        IReadOnlyDictionary<Guid, ChannelAudience> before;
        IReadOnlyDictionary<Guid, ChannelAudience> after;
        FillerPreset preset;
        if (await LockUsersAsync(presetId, cancellationToken).ConfigureAwait(false) is not { } locked)
            return Busy<FillerPresetView>();
        var (held, channels) = locked;
        await using (held)
        {
            await using var db = await contexts.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
            var found = await db.FillerPresets.SingleOrDefaultAsync(p => p.Id == presetId, cancellationToken).ConfigureAwait(false);
            if (found is null || !CanEdit(viewer, found))
                return NotFound<FillerPresetView>();
            preset = found;
            if (input.Version is not { } version)
                return Invalid<FillerPresetView>(new FieldError("version", "The version last read is required.", ProblemText.Of("problems.request.invalid.livetv_version_required")));
            if (version != preset.Version)
                return VersionConflict<FillerPresetView>();
            if (input.Role != preset.Role && channels.Count > 0)
                return Invalid<FillerPresetView>(new FieldError("role", "The role cannot change while a channel uses this preset.",
                    ProblemText.Of("problems.request.invalid.livetv_filler_role_locked")));
            var owner = await visibility.GetViewerAsync(preset.OwnerUserId, cancellationToken).ConfigureAwait(false)
                ?? new ItemViewer(preset.OwnerUserId, false, new HashSet<Guid>(), null, UnratedPolicy.Hide);
            if (await ApplyAsync(db, preset, input, owner, isNew: false, cancellationToken).ConfigureAwait(false) is { } invalid)
                return Invalid<FillerPresetView>(invalid);
            preset.UpdatedAt = time.GetUtcNow();

            before = await audiences.LoadAsync(db, channels, cancellationToken).ConfigureAwait(false);
            await using (var transaction = await db.Database.BeginTransactionAsync(cancellationToken).ConfigureAwait(false))
            {
                try
                {
                    await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
                }
                catch (DbUpdateConcurrencyException)
                {
                    return VersionConflict<FillerPresetView>();
                }
                await MarkAsync(db, channels, raiseScheduleVersion: false, cancellationToken).ConfigureAwait(false);
                await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
            }
            after = await audiences.LoadAsync(db, channels, cancellationToken).ConfigureAwait(false);
        }
        await PublishAsync(before, after, cancellationToken).ConfigureAwait(false);
        return LiveTvResult<FillerPresetView>.Ok(View(viewer, preset));
    }

    public async Task<LiveTvResult<bool>> DeleteAsync(ItemViewer viewer, Guid presetId, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(viewer);
        if (await FindAsync(viewer, presetId, cancellationToken).ConfigureAwait(false) is { } missing)
            return missing.Cast<bool>();
        IReadOnlyDictionary<Guid, ChannelAudience> before;
        IReadOnlyDictionary<Guid, ChannelAudience> after;
        if (await LockUsersAsync(presetId, cancellationToken).ConfigureAwait(false) is not { } locked)
            return Busy<bool>();
        var (held, channels) = locked;
        await using (held)
        {
            await using var db = await contexts.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
            var found = await db.FillerPresets.AsNoTracking().SingleOrDefaultAsync(p => p.Id == presetId, cancellationToken).ConfigureAwait(false);
            if (found is null || !CanEdit(viewer, found))
                return NotFound<bool>();
            before = await audiences.LoadAsync(db, channels, cancellationToken).ConfigureAwait(false);
            await using (var transaction = await db.Database.BeginTransactionAsync(cancellationToken).ConfigureAwait(false))
            {
                await MarkAsync(db, channels, raiseScheduleVersion: true, cancellationToken).ConfigureAwait(false);
                await db.FillerPresets.Where(p => p.Id == presetId).ExecuteDeleteAsync(cancellationToken).ConfigureAwait(false);
                await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
            }
            after = await audiences.LoadAsync(db, channels, cancellationToken).ConfigureAwait(false);
        }
        await PublishAsync(before, after, cancellationToken).ConfigureAwait(false);
        return LiveTvResult<bool>.Ok(true, StatusCodes.Status204NoContent);
    }

    private sealed record Missing(int Status, string Code, string Message)
    {
        public LiveTvResult<T> Cast<T>() => LiveTvResult<T>.Fail(Status, Code, Message);
    }

    private async Task<Missing?> FindAsync(ItemViewer viewer, Guid presetId, CancellationToken cancellationToken)
    {
        await using var db = await contexts.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        var owner = await db.FillerPresets.AsNoTracking().Where(p => p.Id == presetId).Select(p => (Guid?)p.OwnerUserId)
            .SingleOrDefaultAsync(cancellationToken).ConfigureAwait(false);
        return owner is { } id && (viewer.IsAdmin || viewer.UserId == id)
            ? null
            : new Missing(StatusCodes.Status404NotFound, LiveTvErrors.FillerPresetNotFound, "Filler preset not found.");
    }

    /// <summary>
    /// Takes <c>channel:{id}</c> of every channel using the preset. A channel that starts using it between the read and the
    /// lock is caught by reading again under the lock and retrying with the larger set; null when the set is still growing
    /// after <see cref="LockRounds"/> rounds (no lock held then).
    /// </summary>
    private async Task<(IAsyncDisposable Held, IReadOnlyList<Guid> Channels)?> LockUsersAsync(Guid presetId, CancellationToken cancellationToken)
    {
        var channels = await ChannelsUsingAsync(presetId, cancellationToken).ConfigureAwait(false);
        for (var round = 1; round <= LockRounds; round++)
        {
            var held = await locks.AcquireAllAsync(channels.Select(JobLockKeys.Channel), cancellationToken).ConfigureAwait(false);
            var again = await ChannelsUsingAsync(presetId, cancellationToken).ConfigureAwait(false);
            if (again.All(channels.Contains))
                return (held, again);
            await held.DisposeAsync().ConfigureAwait(false);
            channels = [.. channels.Union(again).Order()];
        }
        LogLockUnstable(logger, presetId, channels.Count);
        return null;
    }

    private async Task<IReadOnlyList<Guid>> ChannelsUsingAsync(Guid presetId, CancellationToken cancellationToken)
    {
        await using var db = await contexts.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        return await db.ChannelFillers.AsNoTracking().Where(f => f.FillerPresetId == presetId).Select(f => f.ChannelId).Distinct().OrderBy(id => id)
            .ToListAsync(cancellationToken).ConfigureAwait(false);
    }

    private static async Task MarkAsync(SnugshelfDbContext db, IReadOnlyList<Guid> channels, bool raiseScheduleVersion, CancellationToken cancellationToken)
    {
        foreach (var chunk in channels.Chunk(ChunkSize))
        {
            var rows = db.Channels.Where(c => chunk.Contains(c.Id));
            if (raiseScheduleVersion)
            {
                await rows.ExecuteUpdateAsync(u => u.SetProperty(c => c.RatingStale, true).SetProperty(c => c.ScheduleVersion, c => c.ScheduleVersion + 1),
                    cancellationToken).ConfigureAwait(false);
            }
            else
            {
                await rows.ExecuteUpdateAsync(u => u.SetProperty(c => c.RatingStale, true), cancellationToken).ConfigureAwait(false);
            }
        }
    }

    private async Task PublishAsync(IReadOnlyDictionary<Guid, ChannelAudience> before, IReadOnlyDictionary<Guid, ChannelAudience> after,
        CancellationToken cancellationToken)
    {
        foreach (var (channelId, audience) in after.OrderBy(a => a.Key))
        {
            if (before.TryGetValue(channelId, out var old))
                events.Updated(channelId, old, audience);
        }
        if (after.Count == 0)
            return;
        var now = time.GetUtcNow();
        try
        {
            await requests.RequestAsync([.. after.Keys.Order().Select(id => new ChannelScheduleRequest(id, ChannelScheduleOperation.RebuildFrom, now))],
                cancellationToken).ConfigureAwait(false);
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            LogRequestFailed(logger, e, after.Count);
        }
    }

    /// <summary>Copies and checks <paramref name="input"/>; <paramref name="owner"/> is the view whose library access counts.</summary>
    private async Task<FieldError?> ApplyAsync(SnugshelfDbContext db, FillerPreset preset, FillerPresetInput input, ItemViewer owner, bool isNew,
        CancellationToken cancellationToken)
    {
        var name = input.Name?.Trim() ?? "";
        if (name.Length is 0 or > FillerPreset.MaxNameLength)
            return new("name", $"1 to {FillerPreset.MaxNameLength} characters.", LiveTvChannelService.NameLength(FillerPreset.MaxNameLength));
        if (!Enum.IsDefined(input.Role))
            return new("role", "Unknown role.", LiveTvChannelService.UnknownChoice);
        if (!Enum.IsDefined(input.Condition))
            return new("condition", "Unknown condition.", LiveTvChannelService.UnknownChoice);
        if (input.Role is FillerRole.MidRoll or FillerRole.Tail or FillerRole.Fallback && input.Condition != FillerCondition.Always)
            return new("condition", "Mid-roll, tail and fallback presets only take the condition 'always'.", ProblemText.Of("problems.request.invalid.livetv_condition_always"));
        if (!Enum.IsDefined(input.Order))
            return new("order", "Unknown order.", LiveTvChannelService.UnknownChoice);
        if (input.ClipCount is < MinClipCount or > MaxClipCount)
            return new("clipCount", $"{MinClipCount} to {MaxClipCount}.", Range(MinClipCount, MaxClipCount));
        if (input.Role == FillerRole.MidRoll)
        {
            if (input.MidRollMode is not { } mode || !Enum.IsDefined(mode))
                return new("midRollMode", "A mid-roll preset needs midRollMode.", ProblemText.Of("problems.request.invalid.livetv_mid_roll_mode_required"));
            if (input.IntervalMinutes is not (>= MinIntervalMinutes and <= MaxIntervalMinutes))
                return new("intervalMinutes", $"A mid-roll preset needs intervalMinutes {MinIntervalMinutes} to {MaxIntervalMinutes}.",
                    ProblemText.Of("problems.request.invalid.livetv_interval_range", ("min", MinIntervalMinutes), ("max", MaxIntervalMinutes)));
        }
        else
        {
            if (input.MidRollMode is not null)
                return new("midRollMode", "Only a mid-roll preset has midRollMode.", MidRollOnly);
            if (input.IntervalMinutes is not null)
                return new("intervalMinutes", "Only a mid-roll preset has intervalMinutes.", MidRollOnly);
        }
        var spacing = input.MinSpacingMinutes ?? DefaultSpacingMinutes;
        if (spacing is < 0 or > MaxSpacingMinutes)
            return new("minSpacingMinutes", $"0 to {MaxSpacingMinutes}.", Range(0, MaxSpacingMinutes));
        string? tag = null;
        if (!string.IsNullOrWhiteSpace(input.ClipTag) && (tag = ClipTags.Normalize(input.ClipTag)) is null)
            return new("clipTag", $"At most {ClipTags.MaxLength} characters after normalizing.", ProblemText.Of("problems.request.invalid.livetv_clip_tag_length", ("max", ClipTags.MaxLength)));
        if (input.ClipLibraryId is null && tag is null)
            return new("clipLibraryId", "A clip library, a clip tag or both.", ProblemText.Of("problems.request.invalid.livetv_clip_source"));
        if (input.ClipLibraryId is { } libraryId && (isNew || libraryId != preset.ClipLibraryId))
        {
            var fillerTypes = kinds.LibraryTypesWith(ItemKindFlags.FillerCapable);
            var clips = await db.Libraries.AsNoTracking().AnyAsync(l => l.Id == libraryId && fillerTypes.Contains(l.Type) && l.DeletingAt == null,
                cancellationToken).ConfigureAwait(false);
            if (!clips || !(owner.IsAdmin || owner.LibraryIds.Contains(libraryId)))
                return new("clipLibraryId", "Must be a clips library the owner can access.", ProblemText.Of("problems.request.invalid.livetv_clip_library"));
        }

        preset.Name = name;
        preset.Role = input.Role;
        preset.Condition = input.Condition;
        preset.MidRollMode = input.MidRollMode;
        preset.IntervalMinutes = input.IntervalMinutes;
        preset.MinSpacingMinutes = spacing;
        preset.ClipCount = input.ClipCount;
        preset.Order = input.Order;
        preset.ClipLibraryId = input.ClipLibraryId;
        preset.ClipTag = tag;
        return null;
    }

    private static bool CanEdit(ItemViewer viewer, FillerPreset preset) => viewer.IsAdmin || viewer.UserId == preset.OwnerUserId;

    private static FillerPresetView View(ItemViewer viewer, FillerPreset p) =>
        new(p.Id, p.OwnerUserId, p.Name, p.Role, p.Condition, p.MidRollMode, p.IntervalMinutes, p.MinSpacingMinutes, p.ClipCount, p.Order,
            p.ClipLibraryId, p.ClipTag, p.CreatedAt, p.UpdatedAt, p.Version, CanEdit(viewer, p));

    private static LiveTvResult<T> NotFound<T>() =>
        LiveTvResult<T>.Fail(StatusCodes.Status404NotFound, LiveTvErrors.FillerPresetNotFound, "Filler preset not found.");

    private static LiveTvResult<T> VersionConflict<T>() =>
        LiveTvResult<T>.Fail(StatusCodes.Status409Conflict, LiveTvErrors.FillerPresetVersionConflict, "The filler preset changed meanwhile, read it again.");

    private static LiveTvResult<T> Busy<T>() =>
        LiveTvResult<T>.Fail(StatusCodes.Status409Conflict, LiveTvErrors.FillerPresetVersionConflict,
            "Channels kept starting to use the filler preset meanwhile, try again.", ProblemText.Of("problems.filler_preset.version_conflict.busy"));

    private static LiveTvResult<T> Invalid<T>(FieldError error) => error.Fail<T>(LiveTvFields.RequestInvalid);

    private static ProblemText Range(int min, int max) => ProblemText.Of("problems.request.invalid.livetv_range", ("min", min), ("max", max));

    private static ProblemText MidRollOnly => ProblemText.Of("problems.request.invalid.livetv_mid_roll_only");

    [LoggerMessage(Level = LogLevel.Warning, Message = "Requesting rebuilds for {Channels} channels after a filler preset write failed")]
    private static partial void LogRequestFailed(ILogger logger, Exception exception, int channels);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Filler preset {PresetId} not written: its channels kept changing while locking {Channels} channels")]
    private static partial void LogLockUnstable(ILogger logger, Guid presetId, int channels);
}
