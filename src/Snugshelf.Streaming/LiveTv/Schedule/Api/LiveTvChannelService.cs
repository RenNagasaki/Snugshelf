using System.Linq.Expressions;
using System.Security.Cryptography;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Snugshelf.Core.Configuration;
using Snugshelf.Core.Data;
using Snugshelf.Core.Entities;
using Snugshelf.Core.Items;
using Snugshelf.Core.Items.Kinds;
using Snugshelf.Core.Jobs;
using Snugshelf.Core.LiveTv;
using Snugshelf.Core.Playback;
using Snugshelf.Core.Problems;
using Snugshelf.Core.Scheduling;
using Snugshelf.Data;
using Snugshelf.Data.LiveTv;
using Snugshelf.Data.Playback;
using Snugshelf.Streaming.LiveTv.Schedule.Audience;

namespace Snugshelf.Streaming.LiveTv.Schedule.Api;

/// <summary>
/// <see cref="ILiveTvChannels"/> (LIVE_TV "API", work package "Channels"): every channel write takes <c>channel:{id}</c>,
/// checks the version, commits, then publishes through <see cref="ChannelEvents"/> and requests schedule jobs. Channels
/// the caller may not see (<see cref="ChannelAccess.CanSee"/>) answer 404 like missing ones; visible channels of
/// another owner answer 403 on writes. Split by topic: channels here, schedule, read side and logo in the partial files.
/// </summary>
public sealed partial class LiveTvChannelService(
    IDbContextFactory<SnugshelfDbContext> contexts,
    IJobLock locks,
    ChannelAudienceLoader audiences,
    ChannelEvents events,
    IChannelScheduleRequests requests,
    IJobScheduler scheduler,
    IItemVisibilityCache visibility,
    IItemKinds kinds,
    ISessionRegistry sessions,
    ChannelLogoFiles logos,
    SnugshelfSettings settings,
    TimeProvider time,
    ILogger<LiveTvChannelService> logger) : ILiveTvChannels
{
    private const int ChunkSize = 500;

    private static readonly int[] RoundStartChoices = [5, 6, 10, 12, 15, 20, 30, 60];

    private static readonly Expression<Func<User, bool>> IsActiveUser = u => !u.IsSystem && !u.Disabled;

    public async Task<LiveTvResult<ChannelView>> GetAsync(ItemViewer viewer, Guid channelId, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(viewer);
        await using var db = await contexts.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        var row = await audiences.LoadChannelAsync(db, channelId, cancellationToken).ConfigureAwait(false);
        if (Gate<ChannelView>(viewer, row, edit: false) is { } failure)
            return failure;
        return LiveTvResult<ChannelView>.Ok(await ViewAsync(db, viewer, row!, cancellationToken).ConfigureAwait(false));
    }

    public async Task<LiveTvResult<ChannelView>> CreateAsync(ItemViewer viewer, ChannelCreate create, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(viewer);
        ArgumentNullException.ThrowIfNull(create);
        Guid channelId;
        for (var attempt = 0; ; attempt++)
        {
            await using var db = await contexts.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
            if (!await CreatorRights.CanCreateAsync(db, viewer.UserId, viewer.IsAdmin, cancellationToken).ConfigureAwait(false))
                return LiveTvResult<ChannelView>.Fail(StatusCodes.Status403Forbidden, LiveTvErrors.CreateForbidden, "You may not create channels.",
                    ProblemText.Of("problems.channel.create_forbidden"));
            var now = time.GetUtcNow();
            var channel = new Snugshelf.Core.Entities.Channel
            {
                Name = create.Name?.Trim() ?? "",
                Description = Trimmed(create.Description),
                OwnerUserId = viewer.UserId,
                Visibility = create.Visibility,
                Playback = create.Playback,
                Seed = BitConverter.ToInt64(RandomNumberGenerator.GetBytes(sizeof(long))),
                Epoch = new DateTimeOffset(now.UtcTicks - now.UtcTicks % TimeSpan.TicksPerSecond, TimeSpan.Zero),
                TimeZone = Trimmed(create.TimeZone) ?? DefaultTimeZone(),
                RoundStartMinutes = create.RoundStartMinutes,
                ProfileKey = create.ProfileKey?.Trim() ?? "",
                LowProfileKey = Trimmed(create.LowProfileKey),
                AudioLanguage = Trimmed(create.AudioLanguage),
                SubtitleRule = create.SubtitleRule,
                SubtitleLanguage = Trimmed(create.SubtitleLanguage),
                LogoPosition = create.LogoPosition ?? default,
                LogoMode = create.LogoMode ?? default,
                CreatedAt = now,
                UpdatedAt = now,
            };
            if (Validate(channel) is { } invalid)
                return Invalid<ChannelView>(invalid);
            if (create.Number is { } explicitNumber)
            {
                if (explicitNumber < 1)
                    return Invalid<ChannelView>(NumberTooLow());
                if (await NumberTakenAsync(db, explicitNumber, null, cancellationToken).ConfigureAwait(false))
                    return NumberTaken<ChannelView>();
            }
            var members = (create.MemberIds ?? []).Distinct().ToList();
            if (!await ActiveUsersAsync(db, members, cancellationToken).ConfigureAwait(false))
                return Invalid<ChannelView>(InactiveMembers());
            channel.Number = create.Number ?? (await db.Channels.MaxAsync(c => (int?)c.Number, cancellationToken).ConfigureAwait(false) ?? 0) + 1;
            db.Channels.Add(channel);
            db.ChannelMembers.AddRange(members.Select(m => new ChannelMember { ChannelId = channel.Id, UserId = m }));
            try
            {
                await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
                channelId = channel.Id;
                break;
            }
            catch (DbUpdateException) when (!cancellationToken.IsCancellationRequested)
            {
                if (!await NumberTakenAsync(channel.Number, cancellationToken).ConfigureAwait(false))
                    throw;
                if (attempt > 0 || create.Number is not null)
                    return NumberTaken<ChannelView>();
            }
        }

        await using var read = await contexts.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        var created = await audiences.LoadChannelAsync(read, channelId, cancellationToken).ConfigureAwait(false);
        if (created is null)
            return NotFound<ChannelView>();
        events.Updated(channelId, created.Audience, created.Audience);
        await RequestAsync(new ChannelScheduleRequest(channelId, ChannelScheduleOperation.Extend), cancellationToken).ConfigureAwait(false);
        return LiveTvResult<ChannelView>.Ok(await ViewAsync(read, viewer, created, cancellationToken).ConfigureAwait(false), StatusCodes.Status201Created);
    }

    public async Task<LiveTvResult<ChannelView>> UpdateAsync(ItemViewer viewer, Guid channelId, ChannelPatch patch, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(viewer);
        ArgumentNullException.ThrowIfNull(patch);
        ChannelWithAudience before;
        ChannelWithAudience? after;
        bool rebuild;
        await using (await locks.AcquireAsync(JobLockKeys.Channel(channelId), cancellationToken).ConfigureAwait(false))
        {
            await using var db = await contexts.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
            var row = await audiences.LoadChannelAsync(db, channelId, cancellationToken).ConfigureAwait(false);
            if (Gate<ChannelView>(viewer, row, edit: true) is { } failure)
                return failure;
            before = row!;
            var ownerChange = patch.OwnerUserId is { } newOwner && newOwner != before.Channel.OwnerUserId;
            if (ownerChange && !viewer.IsAdmin)
                return LiveTvResult<ChannelView>.Fail(StatusCodes.Status403Forbidden, LiveTvErrors.EditForbidden, "Only admins change the owner.",
                    ProblemText.Of("problems.channel.edit_forbidden.owner"));
            if (patch.Version != before.Channel.Version)
                return VersionConflict<ChannelView>();
            if (ClearError(patch) is { } clearError)
                return Invalid<ChannelView>(clearError);

            var channel = await db.Channels.SingleAsync(c => c.Id == channelId, cancellationToken).ConfigureAwait(false);
            Apply(channel, patch);
            if (Validate(channel) is { } invalid)
                return Invalid<ChannelView>(invalid);
            if (patch.Number is { } number && number != before.Channel.Number)
            {
                if (number < 1)
                    return Invalid<ChannelView>(NumberTooLow());
                if (await NumberTakenAsync(db, number, channelId, cancellationToken).ConfigureAwait(false))
                    return NumberTaken<ChannelView>();
            }
            if (ownerChange)
            {
                if (!await ActiveUsersAsync(db, [patch.OwnerUserId!.Value], cancellationToken).ConfigureAwait(false))
                    return Invalid<ChannelView>(new FieldError("ownerUserId", "The owner must be an existing, active user.",
                        ProblemText.Of("problems.request.invalid.livetv_owner")));
                channel.OwnerUserId = patch.OwnerUserId!.Value;
                channel.RatingStale = true;
            }
            if (patch.MemberIds is { } memberIds)
            {
                var wanted = memberIds.Distinct().ToHashSet();
                if (!await ActiveUsersAsync(db, wanted, cancellationToken).ConfigureAwait(false))
                    return Invalid<ChannelView>(InactiveMembers());
                var current = await db.ChannelMembers.Where(m => m.ChannelId == channelId).ToListAsync(cancellationToken).ConfigureAwait(false);
                db.ChannelMembers.RemoveRange(current.Where(m => !wanted.Contains(m.UserId)));
                db.ChannelMembers.AddRange(wanted.Except(current.Select(m => m.UserId)).Select(m => new ChannelMember { ChannelId = channelId, UserId = m }));
            }
            rebuild = ownerChange
                || !string.Equals(channel.TimeZone, before.Channel.TimeZone, StringComparison.Ordinal)
                || channel.RoundStartMinutes != before.Channel.RoundStartMinutes;
            channel.UpdatedAt = time.GetUtcNow();
            try
            {
                await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
            }
            catch (DbUpdateConcurrencyException)
            {
                return VersionConflict<ChannelView>();
            }
            catch (DbUpdateException) when (!cancellationToken.IsCancellationRequested)
            {
                if (!await NumberTakenAsync(channel.Number, cancellationToken).ConfigureAwait(false))
                    throw;
                return NumberTaken<ChannelView>();
            }
            db.ChangeTracker.Clear();
            after = await audiences.LoadChannelAsync(db, channelId, cancellationToken).ConfigureAwait(false);
        }
        if (after is null)
            return NotFound<ChannelView>();
        events.Updated(channelId, before.Audience, after.Audience);
        if (rebuild)
            await RequestAsync(new ChannelScheduleRequest(channelId, ChannelScheduleOperation.RebuildFrom, time.GetUtcNow()), cancellationToken).ConfigureAwait(false);
        await using var read = await contexts.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        return LiveTvResult<ChannelView>.Ok(await ViewAsync(read, viewer, after, cancellationToken).ConfigureAwait(false));
    }

    public async Task<LiveTvResult<bool>> DeleteAsync(ItemViewer viewer, Guid channelId, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(viewer);
        ChannelWithAudience before;
        await using (await locks.AcquireAsync(JobLockKeys.Channel(channelId), cancellationToken).ConfigureAwait(false))
        {
            await using var db = await contexts.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
            var row = await audiences.LoadChannelAsync(db, channelId, cancellationToken).ConfigureAwait(false);
            if (Gate<bool>(viewer, row, edit: true) is { } failure)
                return failure;
            before = row!;
            await using (var transaction = await db.Database.BeginTransactionAsync(cancellationToken).ConfigureAwait(false))
            {
                await PlaybackSessionCleanup.CloseOpenAsync(db, db.PlaybackSessions.Where(s => s.ChannelId == channelId), SessionEndReason.Revoked,
                    time.GetUtcNow(), cancellationToken).ConfigureAwait(false);
                await db.Channels.Where(c => c.Id == channelId).ExecuteDeleteAsync(cancellationToken).ConfigureAwait(false);
                await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
            }
            sessions.ApplyEnded(db.SessionEndings.Drain());
        }
        if (before.Channel.LogoHash is { } hash)
            logos.Delete(channelId, hash);
        events.Removed(channelId, before.Audience);
        return LiveTvResult<bool>.Ok(true, StatusCodes.Status204NoContent);
    }

    public async Task<LiveTvResult<Guid>> ResetAsync(ItemViewer viewer, Guid channelId, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(viewer);
        await using var db = await contexts.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        var row = await audiences.LoadChannelAsync(db, channelId, cancellationToken).ConfigureAwait(false);
        if (Gate<Guid>(viewer, row, edit: true) is { } failure)
            return failure;
        var job = await scheduler.EnqueueAsync(ChannelScheduleJobParameters.For(new ChannelScheduleRequest(channelId, ChannelScheduleOperation.Reset)),
            cancellationToken).ConfigureAwait(false);
        return LiveTvResult<Guid>.Ok(job.JobId, StatusCodes.Status202Accepted);
    }

    /// <summary>The one channel access check of the API services: invisible or missing 404, a write by a non-editor 403.</summary>
    internal static LiveTvResult<T>? Gate<T>(ItemViewer viewer, ChannelWithAudience? row, bool edit)
    {
        if (row is null || !ChannelAccess.CanSee(viewer, row.Audience))
            return NotFound<T>();
        if (edit && !CanEdit(viewer, row.Channel.OwnerUserId))
            return LiveTvResult<T>.Fail(StatusCodes.Status403Forbidden, LiveTvErrors.EditForbidden, "Only the owner and admins edit this channel.",
                ProblemText.Of("problems.channel.edit_forbidden"));
        return null;
    }

    private static bool CanEdit(ItemViewer viewer, Guid ownerUserId) => viewer.IsAdmin || viewer.UserId == ownerUserId;

    private static LiveTvResult<T> NotFound<T>() =>
        LiveTvResult<T>.Fail(StatusCodes.Status404NotFound, LiveTvErrors.ChannelNotFound, "Channel not found.");

    private static LiveTvResult<T> VersionConflict<T>() =>
        LiveTvResult<T>.Fail(StatusCodes.Status409Conflict, LiveTvErrors.VersionConflict, "The channel changed meanwhile, read it again.");

    private static LiveTvResult<T> NumberTaken<T>() =>
        LiveTvResult<T>.Fail(StatusCodes.Status409Conflict, LiveTvErrors.NumberTaken, "Another channel has this number.");

    private static LiveTvResult<T> Invalid<T>(FieldError error) => error.Fail<T>(LiveTvFields.RequestInvalid);

    private static FieldError NumberTooLow() =>
        new("number", "The number must be at least 1.", ProblemText.Of("problems.request.invalid.livetv_channel_number", ("min", 1)));

    private static FieldError InactiveMembers() =>
        new("memberIds", "Every member must be an existing, active user.", ProblemText.Of("problems.request.invalid.livetv_members"));

    internal static ProblemText NameLength(int max) => ProblemText.Of("problems.request.invalid.livetv_name_length", ("max", max));

    internal static ProblemText UnknownChoice => ProblemText.Of("problems.request.invalid.livetv_unknown_choice");

    private static ProblemText Language => ProblemText.Of("problems.request.invalid.livetv_language", ("max", UserShowPrefs.MaxLanguageLength));

    private async Task<ChannelView> ViewAsync(SnugshelfDbContext db, ItemViewer viewer, ChannelWithAudience row, CancellationToken cancellationToken)
    {
        var channel = row.Channel;
        string? logoUrl = null;
        if (channel.LogoHash is { } hash)
            logoUrl = logos.UrlFor(viewer.UserId, await GenerationAsync(db, viewer.UserId, cancellationToken).ConfigureAwait(false), channel.Id, hash);
        return new ChannelView(channel.Id, channel.Number, channel.Name, channel.Description, channel.OwnerUserId, channel.Visibility,
            [.. row.Audience.MemberIds.Order()], channel.Playback, channel.TimeZone, channel.RoundStartMinutes, channel.ProfileKey,
            channel.LowProfileKey, channel.AudioLanguage, channel.SubtitleRule, channel.SubtitleLanguage, logoUrl, channel.LogoPosition,
            channel.LogoMode, channel.AgeRating, channel.HasUnrated, channel.RatingStale, channel.CreatedAt, channel.UpdatedAt, channel.Version,
            CanEdit(viewer, channel.OwnerUserId));
    }

    private static Task<long> GenerationAsync(SnugshelfDbContext db, Guid userId, CancellationToken cancellationToken) =>
        db.Users.AsNoTracking().Where(u => u.Id == userId).Select(u => u.TokenGeneration).FirstOrDefaultAsync(cancellationToken);

    private string DefaultTimeZone() =>
        Trimmed(settings.LiveTv.DefaultTimeZone) ?? CronPlan.Zone(settings.Server.TimeZone).Id;

    private FieldError? Validate(Snugshelf.Core.Entities.Channel channel)
    {
        if (channel.Name.Length is 0 or > Snugshelf.Core.Entities.Channel.MaxNameLength)
            return new("name", $"1 to {Snugshelf.Core.Entities.Channel.MaxNameLength} characters.", NameLength(Snugshelf.Core.Entities.Channel.MaxNameLength));
        if (channel.Description is { Length: > Snugshelf.Core.Entities.Channel.MaxDescriptionLength })
            return new("description", $"At most {Snugshelf.Core.Entities.Channel.MaxDescriptionLength} characters.",
                ProblemText.Of("problems.request.invalid.livetv_too_long", ("max", Snugshelf.Core.Entities.Channel.MaxDescriptionLength)));
        if (!Enum.IsDefined(channel.Visibility))
            return new("visibility", "Unknown visibility.", UnknownChoice);
        if (!Enum.IsDefined(channel.Playback))
            return new("playback", "Unknown playback.", UnknownChoice);
        if (channel.TimeZone.Length > Snugshelf.Core.Entities.Channel.MaxTimeZoneLength
            || CronPlan.ResolveZone(channel.TimeZone, null, new List<string>()) is null)
            return new("timeZone", "Not an IANA time zone.", ProblemText.Of("problems.request.invalid.livetv_time_zone"));
        if (channel.RoundStartMinutes is { } minutes && !RoundStartChoices.Contains(minutes))
            return new("roundStartMinutes", "One of 5, 6, 10, 12, 15, 20, 30 or 60.",
                ProblemText.Of("problems.request.invalid.livetv_round_start", ("allowed", string.Join(", ", RoundStartChoices))));
        if (!IsProfile(channel.ProfileKey))
            return new("profileKey", "Not a profile of LiveTv:Profiles.", ProblemText.Of("problems.request.invalid.livetv_profile"));
        if (channel.LowProfileKey is { } low && !IsProfile(low))
            return new("lowProfileKey", "Not a profile of LiveTv:Profiles.", ProblemText.Of("problems.request.invalid.livetv_profile"));
        if (channel.AudioLanguage is { } audio && !IsLanguage(audio))
            return new("audioLanguage", $"A language code of 1 to {UserShowPrefs.MaxLanguageLength} letters or '-'.", Language);
        if (!Enum.IsDefined(channel.SubtitleRule))
            return new("subtitleRule", "Unknown subtitle rule.", UnknownChoice);
        if (channel.SubtitleLanguage is { } subtitle && !IsLanguage(subtitle))
            return new("subtitleLanguage", $"A language code of 1 to {UserShowPrefs.MaxLanguageLength} letters or '-'.", Language);
        if (channel.SubtitleRule == ChannelSubtitleRule.Language && channel.SubtitleLanguage is null)
            return new("subtitleLanguage", "The subtitle rule 'language' needs a subtitle language.",
                ProblemText.Of("problems.request.invalid.livetv_subtitle_language_required"));
        if (!Enum.IsDefined(channel.LogoPosition))
            return new("logoPosition", "Unknown logo position.", UnknownChoice);
        if (!Enum.IsDefined(channel.LogoMode))
            return new("logoMode", "Unknown logo mode.", UnknownChoice);
        return null;
    }

    private bool IsProfile(string key) => settings.LiveTv.Profiles.Any(p => string.Equals(p.Key, key, StringComparison.Ordinal));

    private static bool IsLanguage(string code) =>
        code.Length <= UserShowPrefs.MaxLanguageLength && code.All(c => char.IsAsciiLetter(c) || c == '-');

    private static FieldError? ClearError(ChannelPatch patch)
    {
        foreach (var name in patch.Clear ?? [])
        {
            if (name is null || !ChannelClearableFields.All.Contains(name))
                return new("clear", $"'{name}' cannot be cleared.", ProblemText.Of("problems.request.invalid.livetv_clear_unknown", ("name", name ?? "")));
            var alsoSet = name switch
            {
                ChannelClearableFields.Description => patch.Description is not null,
                ChannelClearableFields.RoundStartMinutes => patch.RoundStartMinutes is not null,
                ChannelClearableFields.LowProfileKey => patch.LowProfileKey is not null,
                ChannelClearableFields.AudioLanguage => patch.AudioLanguage is not null,
                _ => patch.SubtitleLanguage is not null,
            };
            if (alsoSet)
                return new(name, "Set and cleared at once.", ProblemText.Of("problems.request.invalid.livetv_set_and_cleared"));
        }
        return null;
    }

    private static void Apply(Snugshelf.Core.Entities.Channel channel, ChannelPatch patch)
    {
        if (patch.Name is not null)
            channel.Name = patch.Name.Trim();
        if (patch.Number is { } number)
            channel.Number = number;
        if (patch.Visibility is { } visibility)
            channel.Visibility = visibility;
        if (patch.Playback is { } playback)
            channel.Playback = playback;
        if (patch.TimeZone is not null)
            channel.TimeZone = patch.TimeZone.Trim();
        if (patch.RoundStartMinutes is { } minutes)
            channel.RoundStartMinutes = minutes;
        if (patch.ProfileKey is not null)
            channel.ProfileKey = patch.ProfileKey.Trim();
        if (patch.AudioLanguage is not null)
            channel.AudioLanguage = Trimmed(patch.AudioLanguage);
        if (patch.SubtitleRule is { } rule)
            channel.SubtitleRule = rule;
        if (patch.SubtitleLanguage is not null)
            channel.SubtitleLanguage = Trimmed(patch.SubtitleLanguage);
        if (patch.Description is not null)
            channel.Description = Trimmed(patch.Description);
        if (patch.LowProfileKey is not null)
            channel.LowProfileKey = Trimmed(patch.LowProfileKey);
        if (patch.LogoPosition is { } position)
            channel.LogoPosition = position;
        if (patch.LogoMode is { } mode)
            channel.LogoMode = mode;
        foreach (var name in patch.Clear ?? [])
        {
            switch (name)
            {
                case ChannelClearableFields.Description:
                    channel.Description = null;
                    break;
                case ChannelClearableFields.RoundStartMinutes:
                    channel.RoundStartMinutes = null;
                    break;
                case ChannelClearableFields.LowProfileKey:
                    channel.LowProfileKey = null;
                    break;
                case ChannelClearableFields.AudioLanguage:
                    channel.AudioLanguage = null;
                    break;
                case ChannelClearableFields.SubtitleLanguage:
                    channel.SubtitleLanguage = null;
                    break;
            }
        }
    }

    private static string? Trimmed(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    private static Task<bool> NumberTakenAsync(SnugshelfDbContext db, int number, Guid? except, CancellationToken cancellationToken) =>
        db.Channels.AsNoTracking().AnyAsync(c => c.Number == number && c.Id != except, cancellationToken);

    private async Task<bool> NumberTakenAsync(int number, CancellationToken cancellationToken)
    {
        await using var db = await contexts.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        return await db.Channels.AsNoTracking().AnyAsync(c => c.Number == number, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Whether every id is an existing user that is neither a system user nor disabled.</summary>
    private static async Task<bool> ActiveUsersAsync(SnugshelfDbContext db, IReadOnlyCollection<Guid> userIds, CancellationToken cancellationToken)
    {
        var distinct = userIds.Distinct().ToList();
        var found = 0;
        foreach (var chunk in distinct.Chunk(ChunkSize))
        {
            found += await db.Users.AsNoTracking().Where(IsActiveUser).CountAsync(u => chunk.Contains(u.Id), cancellationToken)
                .ConfigureAwait(false);
        }
        return found == distinct.Count;
    }

    /// <summary>Requests after the commit; a failure is logged and never fails the API call (the ticker catches up).</summary>
    private async Task RequestAsync(ChannelScheduleRequest request, CancellationToken cancellationToken)
    {
        try
        {
            await requests.RequestAsync([request], cancellationToken).ConfigureAwait(false);
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            LogRequestFailed(logger, e, request.ChannelId, request.Operation);
        }
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "Requesting {Operation} for channel {ChannelId} failed")]
    private static partial void LogRequestFailed(ILogger logger, Exception exception, Guid channelId, ChannelScheduleOperation operation);
}
