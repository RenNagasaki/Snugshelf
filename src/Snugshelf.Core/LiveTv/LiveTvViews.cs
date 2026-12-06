using Snugshelf.Core.Entities;
using Snugshelf.Core.Playback;

namespace Snugshelf.Core.LiveTv;

/// <summary>
/// One materialized program as clients see it (<c>ProgramView</c>). <see cref="Id"/> stays below 2^53. Points in ms
/// relative to the start of the item.
/// </summary>
public sealed record ProgramView(
    long Id,
    Guid? ItemId,
    string Title,
    ProgramRole Role,
    DateTimeOffset StartsAt,
    DateTimeOffset EndsAt,
    long InPointMs,
    long OutPointMs);

/// <summary>
/// <c>GET /channels</c>: one row per visible channel with the running and the next content program.
/// <see cref="CanEdit"/> is true for admins and the channel's owner.
/// </summary>
public sealed record ChannelSummary(
    Guid Id,
    int Number,
    string Name,
    string? LogoUrl,
    int? AgeRating,
    ProgramView? Now,
    ProgramView? Next,
    bool CanEdit);

/// <summary>
/// A channel (LIVE_TV <c>Channel</c>). <see cref="Version"/> backs <c>PATCH</c>; the schedule version is only exposed as
/// <see cref="ScheduleView.Version"/>. <see cref="LogoUrl"/> is signed per viewer.
/// </summary>
public sealed record ChannelView(
    Guid Id,
    int Number,
    string Name,
    string? Description,
    Guid OwnerUserId,
    ChannelVisibility Visibility,
    IReadOnlyList<Guid> MemberIds,
    ChannelPlayback Playback,
    string TimeZone,
    int? RoundStartMinutes,
    string ProfileKey,
    string? LowProfileKey,
    string? AudioLanguage,
    ChannelSubtitleRule SubtitleRule,
    string? SubtitleLanguage,
    string? LogoUrl,
    LogoPosition LogoPosition,
    LogoMode LogoMode,
    int? AgeRating,
    bool HasUnrated,
    bool RatingStale,
    DateTimeOffset CreatedAt,
    DateTimeOffset UpdatedAt,
    long Version,
    bool CanEdit);

/// <summary>
/// <c>POST /channels</c>. Without <see cref="Number"/> the next free number; without <see cref="TimeZone"/>
/// <c>LiveTv:DefaultTimeZone</c>.
/// </summary>
public sealed record ChannelCreate(
    string Name,
    ChannelVisibility Visibility,
    ChannelPlayback Playback,
    string ProfileKey,
    ChannelSubtitleRule SubtitleRule,
    int? Number = null,
    IReadOnlyList<Guid>? MemberIds = null,
    string? TimeZone = null,
    int? RoundStartMinutes = null,
    string? AudioLanguage = null,
    string? SubtitleLanguage = null,
    string? Description = null,
    string? LowProfileKey = null,
    LogoPosition? LogoPosition = null,
    LogoMode? LogoMode = null);

/// <summary>
/// <c>PATCH /channels/{id}</c>: missing fields stay unchanged, <see cref="Clear"/> names nullable fields to empty
/// (<see cref="ChannelClearableFields"/>). <see cref="OwnerUserId"/> admins only. <see cref="Version"/> is required.
/// </summary>
public sealed record ChannelPatch(
    long Version,
    string? Name = null,
    int? Number = null,
    ChannelVisibility? Visibility = null,
    IReadOnlyList<Guid>? MemberIds = null,
    ChannelPlayback? Playback = null,
    string? TimeZone = null,
    int? RoundStartMinutes = null,
    string? ProfileKey = null,
    string? AudioLanguage = null,
    ChannelSubtitleRule? SubtitleRule = null,
    string? SubtitleLanguage = null,
    string? Description = null,
    string? LowProfileKey = null,
    LogoPosition? LogoPosition = null,
    LogoMode? LogoMode = null,
    Guid? OwnerUserId = null,
    IReadOnlyList<string>? Clear = null);

/// <summary>Names allowed in <see cref="ChannelPatch.Clear"/> (camelCase field names); an unknown name is 400 <c>request.invalid</c>.</summary>
public static class ChannelClearableFields
{
    public const string Description = "description";
    public const string RoundStartMinutes = "roundStartMinutes";
    public const string LowProfileKey = "lowProfileKey";
    public const string AudioLanguage = "audioLanguage";
    public const string SubtitleLanguage = "subtitleLanguage";

    public static IReadOnlySet<string> All { get; } = new HashSet<string>(StringComparer.Ordinal)
    {
        Description, RoundStartMinutes, LowProfileKey, AudioLanguage, SubtitleLanguage,
    };
}

/// <summary>
/// The editable schedule of a channel (LIVE_TV <c>Schedule</c>), read and fully replaced. <see cref="Fillers"/> are
/// channel-wide, block fillers sit in their block. <see cref="Version"/> is <c>Channel.ScheduleVersion</c>.
/// </summary>
public sealed record ScheduleView(
    IReadOnlyList<ScheduleBlockView> Blocks,
    IReadOnlyList<ChannelFillerView> Fillers,
    long Version);

/// <summary>
/// A block in list order (the index). <see cref="Id"/> null on <c>PUT</c> = new block. <see cref="StartLocal"/> in the
/// channel time zone.
/// </summary>
public sealed record ScheduleBlockView(
    Guid? Id,
    string? Name,
    IReadOnlyList<DayOfWeek> Days,
    TimeOnly StartLocal,
    IReadOnlyList<ScheduleEntryView> Entries,
    IReadOnlyList<ChannelFillerView> Fillers);

/// <summary>
/// An entry in list order. <see cref="Id"/> null on <c>PUT</c> = new entry; a kept id keeps its source position.
/// <see cref="SourceTitle"/> and <see cref="SourceForbidden"/> are read-only (editor warning) and ignored on <c>PUT</c>.
/// </summary>
public sealed record ScheduleEntryView(
    Guid? Id,
    ScheduleSourceKind SourceKind,
    Guid? SourceItemId,
    Guid? SourcePlaylistId,
    ScheduleOrder Order,
    SchedulePlayMode PlayMode,
    int? Count,
    int? DurationMinutes,
    TimeOnly? FixedStartLocal,
    int? MinRepeatDistance,
    string? CustomTitle,
    bool KeepMultiPartTogether,
    string? SourceTitle = null,
    bool SourceForbidden = false);

/// <summary>A filler preset assigned to a role, channel-wide or in a block. Its role must equal the preset's role.</summary>
public sealed record ChannelFillerView(FillerRole Role, Guid FillerPresetId);

/// <summary><c>GET /channels/{id}/now</c>: the program at the server time (or <c>at</c>), the offset into it and the next one.</summary>
public sealed record NowView(
    DateTimeOffset ServerTime,
    ProgramView Program,
    long OffsetMs,
    ProgramView? Next);

/// <summary>A channel in <c>GET /guide</c> with its content programs in the window.</summary>
public sealed record GuideChannel(
    Guid Id,
    int Number,
    string Name,
    string? LogoUrl,
    IReadOnlyList<ProgramView> Programs);

/// <summary>
/// <c>POST /channels/{id}/play</c>. The device comes from the access token like <c>decide</c>. <see cref="Mode"/> overrides
/// the effective mode, <see cref="Profile"/> picks a live HLS profile; <see cref="DeviceProfile"/> (with
/// <see cref="MaxBitrate"/> and <see cref="UiLanguage"/> as in <c>decide</c>) is required for client stitching.
/// </summary>
public sealed record ChannelPlayRequest(
    LiveTvPlayback? Mode = null,
    string? Profile = null,
    DeviceProfile? DeviceProfile = null,
    long? MaxBitrate = null,
    string? UiLanguage = null);

/// <summary>Answer of <c>play</c>: exactly one of <see cref="Live"/> and <see cref="Stitch"/>, per <see cref="Mode"/>.</summary>
public sealed record ChannelPlayResponse(LiveTvPlayback Mode, LivePlay? Live = null, StitchPlay? Stitch = null);

/// <summary>Live HLS: the viewer id of the <c>l1</c> token and the signed playlist URL.</summary>
public sealed record LivePlay(Guid ViewerId, string Url, string Profile, DateTimeOffset ServerTime);

/// <summary>Client stitching: the current program and the <c>decide</c> result of its session at the planned offset.</summary>
/// <param name="Now">The program at the server time, the offset into it and the next program.</param>
/// <param name="Decision">
/// Null when the program at the server time has no item (dead air, the running program of a purged item), or when
/// <c>decide</c> through the channel refuses its item as not playable at all: 404 <c>item.not_found</c> (removed, outside
/// the decide window), 409 <c>playback.not_playable</c>, <c>playback.parts_unavailable</c> or
/// <c>playback.parts_incompatible</c> (the item exists but has no playable file or parts). No session is opened then, the
/// answer is 200 and the client shows the slate until <c>Now.Program.EndsAt</c>. A null decision is never an error, also
/// when <c>Now.Program.ItemId</c> is set. Every other decide failure (limits, transcode space, bitrate, profile) keeps its
/// status and code; the play handler never answers 404 except <c>channel.not_found</c>.
/// </param>
/// <param name="PreloadLeadSeconds"><c>LiveTv:PreloadLeadSeconds</c>: how early the client prepares the next program.</param>
public sealed record StitchPlay(NowView Now, DecideResponse? Decision, int PreloadLeadSeconds);

/// <summary>Progress report of a live HLS viewer; the answer of the progress route is <c>SessionView</c>.</summary>
/// <param name="At">The program date-time on screen.</param>
/// <param name="Paused">Whether the player is paused.</param>
public sealed record LiveProgressRequest(DateTimeOffset At, bool Paused);

/// <summary>Start of a time shift of a live HLS viewer.</summary>
/// <param name="At">
/// At or before now and at or after the start of the viewer's last content program, i.e. within the current content
/// program or the last content program before it (filler programs never count); otherwise 404 <c>request.not_found</c>.
/// </param>
public sealed record LiveTimeshiftRequest(DateTimeOffset At);

/// <summary>A time shift stream of a live HLS viewer.</summary>
/// <param name="Url">The signed shift playlist URL.</param>
/// <param name="Rev">Identifies one shift stream of the viewer; shift streams are keyed by viewer id plus rev.</param>
/// <param name="StartsAt">The program date-time of the first shift segment.</param>
public sealed record LiveTimeshiftView(string Url, string Rev, DateTimeOffset StartsAt);

/// <summary>
/// <c>GET /livetv/options</c>: the configured live HLS profiles in order, the time zone of new channels without one
/// (<c>LiveTv:DefaultTimeZone</c>, else the server zone) and the caller's effective right to create channels.
/// </summary>
public sealed record LiveTvOptionsView(IReadOnlyList<LiveTvProfileView> Profiles, string DefaultTimeZone, bool CanCreateChannels);

/// <summary>One configured live HLS profile (<c>LiveTv:Profiles</c>); <see cref="VideoBitrate"/> in bit/s.</summary>
public sealed record LiveTvProfileView(string Key, int Width, int Height, int Fps, long VideoBitrate);

/// <summary>An entry of the editor user directory <c>GET /livetv/users</c>.</summary>
/// <param name="Id">The user id.</param>
/// <param name="Name">The user's sign-in name (there is no separate display name).</param>
public sealed record LiveTvUserView(Guid Id, string Name);

/// <summary>A filler preset (LIVE_TV <c>FillerPreset</c>).</summary>
public sealed record FillerPresetView(
    Guid Id,
    Guid OwnerUserId,
    string Name,
    FillerRole Role,
    FillerCondition Condition,
    MidRollMode? MidRollMode,
    int? IntervalMinutes,
    int MinSpacingMinutes,
    int ClipCount,
    FillerOrder Order,
    Guid? ClipLibraryId,
    string? ClipTag,
    DateTimeOffset CreatedAt,
    DateTimeOffset UpdatedAt,
    long Version,
    bool CanEdit);

/// <summary>
/// <c>POST</c> and <c>PUT /filler-presets[/{id}]</c> (full replace). <see cref="Version"/> is required on <c>PUT</c>;
/// <see cref="MinSpacingMinutes"/> defaults to 8.
/// </summary>
public sealed record FillerPresetInput(
    string Name,
    FillerRole Role,
    FillerCondition Condition,
    int ClipCount,
    FillerOrder Order,
    MidRollMode? MidRollMode = null,
    int? IntervalMinutes = null,
    int? MinSpacingMinutes = null,
    Guid? ClipLibraryId = null,
    string? ClipTag = null,
    long? Version = null);

/// <summary>Answer of <c>PUT /channels/{id}/logo</c>: the new signed logo URL.</summary>
public sealed record LogoResult(string LogoUrl);

/// <summary>
/// A clip item in <c>GET /clips</c> (LIVE_TV "Wave 0b additions"). <see cref="AgeRating"/> is the per-clip override,
/// <see cref="EffectiveAgeRating"/> the value after the library default.
/// </summary>
public sealed record ClipView(
    Guid Id,
    Guid LibraryId,
    string Title,
    long? RuntimeMs,
    string? ContentRating,
    int? AgeRating,
    int? EffectiveAgeRating,
    IReadOnlyList<ClipTagView> Tags,
    DateTimeOffset AddedAt);

/// <summary>A tag of a clip with where it came from.</summary>
public sealed record ClipTagView(string Tag, ClipTagSource Source);

/// <summary>A page of <c>GET /clips</c>; <see cref="NextCursor"/> null = last page.</summary>
public sealed record ClipPage(IReadOnlyList<ClipView> Items, string? NextCursor);

/// <summary>A tag in <c>GET /clips/tags</c> with the number of clips carrying it.</summary>
public sealed record ClipTagCount(string Tag, int Count);

/// <summary><c>GET /channels/{id}/audio-pins</c>: every audio track pin of the channel, oldest first.</summary>
public sealed record ChannelAudioPinList(IReadOnlyList<ChannelAudioPinView> Items);

/// <summary>
/// One pin. <see cref="Title"/> is the guide title of the item, null with <see cref="Hidden"/> when the caller cannot see
/// the item or it is removed. <see cref="Language"/>, <see cref="TrackTitle"/> and <see cref="Channels"/> describe the
/// pinned track. <see cref="Matched"/>: the pin resolves on every playable version of the item (false without one); null
/// for a hidden item.
/// </summary>
public sealed record ChannelAudioPinView(
    Guid ItemId,
    string? Title,
    bool Hidden,
    int StreamIndex,
    string? Language,
    string? TrackTitle,
    int? Channels,
    bool? Matched);

/// <summary>
/// <c>GET</c> and <c>PUT /channels/{id}/audio-pins/{itemId}</c>: the item's guide title, its playable versions, the
/// embedded audio tracks of <see cref="MediaVersionId"/> (the requested or the default version), the track the pin
/// resolves to on that version (<see cref="PinnedIndex"/>, null without a pin or when it does not resolve) and the track
/// the channel rule picks without a pin (<see cref="RuleIndex"/>, null without audio).
/// </summary>
public sealed record ChannelAudioTracks(
    Guid ItemId,
    string Title,
    Guid MediaVersionId,
    IReadOnlyList<ChannelAudioVersion> Versions,
    IReadOnlyList<ChannelAudioTrack> Tracks,
    int? PinnedIndex,
    int? RuleIndex);

/// <summary>A playable version of the item; clients build the label from size and runtime.</summary>
public sealed record ChannelAudioVersion(Guid Id, bool IsDefault, int? Width, int? Height, long? RuntimeTicks);

/// <summary>An embedded audio track of the primary file; <see cref="Index"/> is the stream index a pin names.</summary>
public sealed record ChannelAudioTrack(int Index, string? Language, string? Title, int? Channels, string? Codec, bool IsDefault);

/// <summary><c>PUT /channels/{id}/audio-pins/{itemId}</c>: an embedded audio stream index of the version (the default one when null).</summary>
public sealed record ChannelAudioPinInput(int? StreamIndex, Guid? MediaVersionId = null);
