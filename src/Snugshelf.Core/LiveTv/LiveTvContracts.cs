using System.Text.Json;
using System.Text.Json.Serialization;
using Snugshelf.Core.Entities;
using Snugshelf.Core.Items;
using Snugshelf.Core.Jobs;
using Snugshelf.Core.Problems;

namespace Snugshelf.Core.LiveTv;

/// <summary>
/// Error codes of the Live TV API (LIVE_TV "API"), every code except <c>playback.*</c>. Texts in the WebUI under
/// <c>errors.*</c> of <c>livetv.json</c>. A channel the caller may not see answers exactly like a missing one.
/// </summary>
public static class LiveTvErrors
{
    /// <summary>404: no channel with this id, or one the caller may not see (same body).</summary>
    public const string ChannelNotFound = "channel.not_found";

    /// <summary>403: the caller may not create channels or filler presets (<c>LiveTvCreators</c>, <c>CanCreateChannels</c>).</summary>
    public const string CreateForbidden = "channel.create_forbidden";

    /// <summary>409: another channel has this number.</summary>
    public const string NumberTaken = "channel.number_taken";

    /// <summary>403: only the owner and admins edit a channel; only admins change <c>ownerUserId</c>.</summary>
    public const string EditForbidden = "channel.edit_forbidden";

    /// <summary>409: the channel or schedule changed since the version the client sent.</summary>
    public const string VersionConflict = "channel.version_conflict";

    /// <summary>403: an entry uses a source from a library the owner has no access to.</summary>
    public const string SourceForbidden = "channel.source_forbidden";

    /// <summary>503: no materialized program at that time yet; a <c>channel-schedule</c> job is enqueued.</summary>
    public const string SchedulePending = "channel.schedule_pending";

    /// <summary>400: the schedule is invalid, with field paths.</summary>
    public const string ScheduleInvalid = "schedule.invalid";

    /// <summary>413: the logo is larger than 1 MiB or 1024 px per side.</summary>
    public const string LogoTooLarge = "logo.too_large";

    /// <summary>415: the logo is neither PNG nor WebP.</summary>
    public const string LogoUnsupported = "logo.unsupported";

    /// <summary>429: the channel run cannot start (<c>LiveTv:MaxActiveChannels</c> or <c>ServerMaxTranscodes</c>).</summary>
    public const string Capacity = "livetv.capacity";

    /// <summary>409: no channel profile fits below the viewer's <c>MaxRemoteBitrate</c>.</summary>
    public const string BitrateLimit = "livetv.bitrate_limit";

    /// <summary>404: no filler preset with this id, or one of another owner for a non-admin (same body).</summary>
    public const string FillerPresetNotFound = "filler_preset.not_found";

    /// <summary>409: the filler preset changed since the version the client sent.</summary>
    public const string FillerPresetVersionConflict = "filler_preset.version_conflict";

    /// <summary>409: the channel already pins the audio track of <see cref="ChannelAudioPin.MaxPerChannel"/> items.</summary>
    public const string AudioPinsFull = "channel.audio_pins_full";

    public static IReadOnlyList<string> All { get; } =
    [
        ChannelNotFound, CreateForbidden, NumberTaken, EditForbidden, VersionConflict, SourceForbidden, SchedulePending,
        ScheduleInvalid, LogoTooLarge, LogoUnsupported, Capacity, BitrateLimit, FillerPresetNotFound, FillerPresetVersionConflict,
        AudioPinsFull,
    ];
}

/// <summary>Admin notice codes of Live TV (scope = channel id).</summary>
public static class LiveTvNotices
{
    /// <summary>
    /// Every filler preset of the channel draws from a library whose type is not registered at this start (its addon is
    /// disabled or missing, ADDONS.md 9.2), or names only a clip tag while no registered type has a filler-capable kind:
    /// the channel plays no fillers until the addon is back.
    /// </summary>
    public const string FillersUnavailable = "livetv.fillers_unavailable";

    public static IReadOnlyList<string> All { get; } = [FillersUnavailable];
}

/// <summary>
/// Value or error of a Live TV operation: <see cref="Status"/> with <see cref="Code"/> (<see cref="LiveTvErrors"/>), the
/// English <see cref="Message"/> (a field path first, see <c>LiveTvFields</c>), and the server text and fields (D173).
/// </summary>
public sealed record LiveTvResult<T>(T? Value, int Status, string? Code = null, string? Message = null, ProblemText? Text = null,
    IReadOnlyList<ProblemField>? Fields = null) : IProblemOutcome
{
    public bool Succeeded => Code is null;

    public static LiveTvResult<T> Ok(T value, int status = 200) => new(value, status);

    public static LiveTvResult<T> Fail(int status, string code, string message) => new(default, status, code, message);

    public static LiveTvResult<T> Fail(int status, string code, string message, ProblemText text, IReadOnlyList<ProblemField>? fields = null) =>
        new(default, status, code, message, text, fields);

    /// <summary>The failure of another operation with its status, code, message, text and fields.</summary>
    public static LiveTvResult<T> Fail(IProblemOutcome failed)
    {
        ArgumentNullException.ThrowIfNull(failed);
        var code = failed.Code ?? throw new ArgumentException("Not a failure.", nameof(failed));
        return new(default, failed.Status, code, failed.Message ?? code, failed.Text, failed.Fields);
    }
}

/// <summary>
/// Channels, schedules, guide and <c>now</c> for the endpoint files (<c>ChannelEndpoints</c>, <c>GuideEndpoints</c>),
/// implemented by <c>m6-schedule</c>. <paramref name="viewer"/> is the caller's view; whoever fails
/// <see cref="ChannelAccess.CanSee"/> gets 404 <see cref="LiveTvErrors.ChannelNotFound"/>.
/// </summary>
public interface ILiveTvChannels
{
    Task<IReadOnlyList<ChannelSummary>> ListAsync(ItemViewer viewer, CancellationToken cancellationToken);

    Task<LiveTvResult<ChannelView>> GetAsync(ItemViewer viewer, Guid channelId, CancellationToken cancellationToken);

    Task<LiveTvResult<ChannelView>> CreateAsync(ItemViewer viewer, ChannelCreate create, CancellationToken cancellationToken);

    Task<LiveTvResult<ChannelView>> UpdateAsync(ItemViewer viewer, Guid channelId, ChannelPatch patch, CancellationToken cancellationToken);

    Task<LiveTvResult<bool>> DeleteAsync(ItemViewer viewer, Guid channelId, CancellationToken cancellationToken);

    /// <summary>Owner and admins only.</summary>
    Task<LiveTvResult<ScheduleView>> GetScheduleAsync(ItemViewer viewer, Guid channelId, CancellationToken cancellationToken);

    /// <summary>Full replace, checked against <see cref="ScheduleView.Version"/>; rebuilds from the end of the running program.</summary>
    Task<LiveTvResult<ScheduleView>> ReplaceScheduleAsync(ItemViewer viewer, Guid channelId, ScheduleView schedule, CancellationToken cancellationToken);

    /// <summary>Enqueues <c>channel-schedule</c> with <see cref="ChannelScheduleOperation.Reset"/>; the value is the job id.</summary>
    Task<LiveTvResult<Guid>> ResetAsync(ItemViewer viewer, Guid channelId, CancellationToken cancellationToken);

    Task<LiveTvResult<LogoResult>> SetLogoAsync(ItemViewer viewer, Guid channelId, Stream content, string? contentType, CancellationToken cancellationToken);

    Task<LiveTvResult<bool>> DeleteLogoAsync(ItemViewer viewer, Guid channelId, CancellationToken cancellationToken);

    /// <summary>
    /// The logo file for the anonymous <c>GET /channels/{id}/logo</c>; <paramref name="signerUserId"/> comes from the
    /// checked signature and must see the channel, otherwise 404.
    /// </summary>
    Task<LiveTvResult<ChannelLogo>> OpenLogoAsync(Guid signerUserId, Guid channelId, string hash, CancellationToken cancellationToken);

    /// <summary>Reads one materialized row, never builds on request; 503 <see cref="LiveTvErrors.SchedulePending"/> without one.</summary>
    Task<LiveTvResult<NowView>> NowAsync(ItemViewer viewer, Guid channelId, DateTimeOffset? at, CancellationToken cancellationToken);

    /// <summary>Content programs from <paramref name="from"/> to <paramref name="to"/> (at most 24 h), fillers folded in by group.</summary>
    Task<LiveTvResult<IReadOnlyList<GuideChannel>>> GuideAsync(ItemViewer viewer, DateTimeOffset from, DateTimeOffset to,
        IReadOnlyCollection<Guid>? channelIds, CancellationToken cancellationToken);

    /// <summary>Configured profiles, the default time zone of new channels and the caller's effective create right.</summary>
    Task<LiveTvOptionsView> OptionsAsync(ItemViewer viewer, CancellationToken cancellationToken);

    /// <summary>Editor user directory: active users a channel editor may pick as members; 403 EditForbidden otherwise.</summary>
    Task<LiveTvResult<IReadOnlyList<LiveTvUserView>>> EditorUsersAsync(ItemViewer viewer, CancellationToken cancellationToken);
}

/// <summary>
/// Audio track pins of a channel (D143, LIVE_TV "API"): every call needs the edit right (admin or owner, 403
/// <see cref="LiveTvErrors.EditForbidden"/>; a channel the caller may not see 404 <see cref="LiveTvErrors.ChannelNotFound"/>).
/// Items go through the caller's visibility: an item the caller cannot see, removed, not playable or without media is 404
/// <c>item.not_found</c> on GET and PUT. A PUT or DELETE that changed a row raises the channel event <c>updated</c>.
/// </summary>
public interface IChannelAudioPins
{
    /// <summary>Every pin of the channel; a hidden or removed item is listed without title.</summary>
    Task<LiveTvResult<ChannelAudioPinList>> ListAsync(ItemViewer viewer, Guid channelId, CancellationToken cancellationToken);

    /// <summary>The playable versions of the item and the embedded audio tracks of <paramref name="mediaVersionId"/> (default when null).</summary>
    Task<LiveTvResult<ChannelAudioTracks>> TracksAsync(ItemViewer viewer, Guid channelId, Guid itemId, Guid? mediaVersionId,
        CancellationToken cancellationToken);

    /// <summary>
    /// Creates or replaces the pin from an embedded audio stream; 400 <c>request.invalid</c> (field <c>streamIndex</c> or
    /// <c>mediaVersionId</c>), 409 <see cref="LiveTvErrors.AudioPinsFull"/> for a new pin beyond the limit.
    /// </summary>
    Task<LiveTvResult<ChannelAudioTracks>> PutAsync(ItemViewer viewer, Guid channelId, Guid itemId, ChannelAudioPinInput? input,
        CancellationToken cancellationToken);

    /// <summary>Removes the pin; succeeds also when there was none.</summary>
    Task<LiveTvResult<bool>> DeleteAsync(ItemViewer viewer, Guid channelId, Guid itemId, CancellationToken cancellationToken);
}

/// <summary>A stored channel logo: absolute path below <c>{Paths:Config}/channel-logos</c> and its media type.</summary>
public sealed record ChannelLogo(string Path, string ContentType);

/// <summary>
/// The schedule engine (<c>m6-schedule</c>), called by the <c>channel-schedule</c> handler under <c>channel:{id}</c>. Every
/// operation ends with the window extended to the horizon. A channel that vanished during the run counts as done.
/// </summary>
public interface IChannelSchedule
{
    /// <summary>Materializes programs up to <c>LiveTv:HorizonHours</c>.</summary>
    Task ExtendAsync(Guid channelId, CancellationToken cancellationToken);

    /// <summary>Drops programs starting after the program running at <paramref name="at"/> and builds again from there.</summary>
    Task RebuildFromAsync(Guid channelId, DateTimeOffset at, CancellationToken cancellationToken);

    /// <summary>Sets every source position back to the start and rebuilds from now.</summary>
    Task ResetAsync(Guid channelId, CancellationToken cancellationToken);

    /// <summary>Recomputes the rating and <c>ChannelLibrary</c> only.</summary>
    Task RecomputeAsync(Guid channelId, CancellationToken cancellationToken);
}

/// <summary>
/// Channel runs of live HLS (<c>m6-livehls</c>): one FFmpeg pipeline per channel and profile, shared by its viewers.
/// A run counts once against <c>ServerMaxTranscodes</c> and <c>LiveTv:MaxActiveChannels</c>.
/// </summary>
public interface IChannelRuns
{
    /// <summary>Starts the run if it is not running; 429 <see cref="LiveTvErrors.Capacity"/> when it cannot start.</summary>
    Task<LiveTvResult<ChannelRunInfo>> StartAsync(Guid channelId, string profileKey, CancellationToken cancellationToken);

    /// <summary>Stops the run and removes its segment folder.</summary>
    Task StopAsync(Guid channelId, string profileKey, CancellationToken cancellationToken);

    /// <summary>Adds a viewer to the run, starting it when it is the first one.</summary>
    Task<LiveTvResult<ChannelRunInfo>> JoinAsync(Guid channelId, string profileKey, Guid viewerId, CancellationToken cancellationToken);

    /// <summary>Removes a viewer; the run stops after <c>LiveTv:IdleSeconds</c> without viewers.</summary>
    void Leave(Guid channelId, string profileKey, Guid viewerId);
}

/// <summary>State of a running channel run.</summary>
public sealed record ChannelRunInfo(Guid ChannelId, string ProfileKey, DateTimeOffset StartedAt, int Viewers);

/// <summary>
/// Answers <c>POST /channels/{id}/play</c> for one effective playback mode; <c>ChannelPlayEndpoints</c> picks the
/// handler whose <see cref="Mode"/> matches (<c>m6-stitch</c> and <c>m6-livehls</c> register one each).
/// </summary>
public interface IChannelPlayHandler
{
    LiveTvPlayback Mode { get; }

    Task<LiveTvResult<ChannelPlayResponse>> PlayAsync(ChannelPlayContext context, CancellationToken cancellationToken);
}

/// <summary>
/// Input of <see cref="IChannelPlayHandler.PlayAsync"/>. <see cref="DeviceId"/> and <see cref="IssuedAtMs"/> come from the
/// access token, like <c>decide</c>; the channel is already checked against <see cref="ChannelAccess.CanSee"/>.
/// </summary>
public sealed record ChannelPlayContext(ItemViewer Viewer, Guid DeviceId, long IssuedAtMs, bool IsRemote, Guid ChannelId, ChannelPlayRequest Request);

/// <summary>A schedule operation of <c>channel-schedule</c> (LIVE_TV "Job, lock and event").</summary>
public enum ChannelScheduleOperation
{
    Extend,
    RebuildFrom,
    Reset,
    Recompute,
}

/// <summary>A request for <see cref="IChannelScheduleRequests"/>; <see cref="At"/> is required for <see cref="ChannelScheduleOperation.RebuildFrom"/> and ignored otherwise.</summary>
public sealed record ChannelScheduleRequest(Guid ChannelId, ChannelScheduleOperation Operation, DateTimeOffset? At = null);

/// <summary>
/// Turns requests into <c>channel-schedule</c> jobs (one queued job per channel, merged). Called after the commit,
/// e.g. by <c>ItemPurger</c> with the drained rebuild collector.
/// </summary>
public interface IChannelScheduleRequests
{
    Task RequestAsync(IReadOnlyCollection<ChannelScheduleRequest> requests, CancellationToken cancellationToken);
}

/// <summary>
/// Parameters of <c>channel-schedule</c> (target <c>Channel</c>). Merge of two queued requests: <c>Reset</c> beats
/// everything, otherwise the earliest <c>RebuildFrom</c>, otherwise <c>Extend</c>; <c>Recompute</c> only when nothing else
/// is queued, because every other operation recomputes too.
/// </summary>
public sealed record ChannelScheduleJobParameters(
    [property: JsonConverter(typeof(JsonStringEnumConverter<ChannelScheduleOperation>))] ChannelScheduleOperation Operation,
    DateTimeOffset? At = null)
{
    public static JobRequest For(ChannelScheduleRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (request.Operation == ChannelScheduleOperation.RebuildFrom && request.At is null)
            throw new ArgumentException("RebuildFrom needs At.", nameof(request));
        return JobRequest.Create(JobKinds.ChannelSchedule, JobTargetTypes.Channel, request.ChannelId,
            new ChannelScheduleJobParameters(request.Operation, request.Operation == ChannelScheduleOperation.RebuildFrom ? request.At : null));
    }

    public static ChannelScheduleJobParameters Merge(ChannelScheduleJobParameters queued, ChannelScheduleJobParameters incoming)
    {
        ArgumentNullException.ThrowIfNull(queued);
        ArgumentNullException.ThrowIfNull(incoming);
        if (queued.Operation == ChannelScheduleOperation.Reset || incoming.Operation == ChannelScheduleOperation.Reset)
            return new(ChannelScheduleOperation.Reset);
        var rebuilds = new[] { queued, incoming }.Where(p => p.Operation == ChannelScheduleOperation.RebuildFrom).ToList();
        if (rebuilds.Count > 0)
            return new(ChannelScheduleOperation.RebuildFrom, rebuilds.Select(p => p.At).Min());
        if (queued.Operation == ChannelScheduleOperation.Extend || incoming.Operation == ChannelScheduleOperation.Extend)
            return new(ChannelScheduleOperation.Extend);
        return new(ChannelScheduleOperation.Recompute);
    }

    public static string MergeJson(string queued, string incoming) =>
        JsonSerializer.Serialize(Merge(Read(queued), Read(incoming)), JobJson.Options);

    private static ChannelScheduleJobParameters Read(string json) =>
        JsonSerializer.Deserialize<ChannelScheduleJobParameters>(json, JobJson.Options) ?? new ChannelScheduleJobParameters(ChannelScheduleOperation.Extend);
}
