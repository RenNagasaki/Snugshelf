namespace Snugshelf.Core.Entities;

/// <summary>
/// A Live TV channel (LIVE_TV "Contracts for wave 0", D135, D136). <see cref="Version"/> backs channel edits,
/// <see cref="ScheduleVersion"/> only schedule and filler writes; the rating fields are written without raising either.
/// </summary>
public sealed class Channel : Entity, IVersioned
{
    public const int MaxNameLength = 200;

    public const int MaxDescriptionLength = 2000;

    public const int MaxTimeZoneLength = 64;

    public const int MaxProfileKeyLength = 32;

    public const int MaxLogoHashLength = 64;

    public int Number { get; set; }

    public string Name { get; set; } = "";

    public string? Description { get; set; }

    public Guid OwnerUserId { get; set; }

    public ChannelVisibility Visibility { get; set; }

    public ChannelPlayback Playback { get; set; }

    public long Seed { get; set; }

    public DateTimeOffset Epoch { get; set; }

    /// <summary>IANA id.</summary>
    public string TimeZone { get; set; } = "";

    public int? RoundStartMinutes { get; set; }

    public string ProfileKey { get; set; } = "";

    public string? LowProfileKey { get; set; }

    public string? AudioLanguage { get; set; }

    public ChannelSubtitleRule SubtitleRule { get; set; }

    public string? SubtitleLanguage { get; set; }

    public string? LogoHash { get; set; }

    public LogoPosition LogoPosition { get; set; }

    public LogoMode LogoMode { get; set; }

    public int? AgeRating { get; set; }

    public bool HasUnrated { get; set; }

    public bool RatingStale { get; set; }

    public DateTimeOffset CreatedAt { get; set; }

    public DateTimeOffset UpdatedAt { get; set; }

    public long ScheduleVersion { get; set; }

    public long Version { get; set; }
}

/// <summary>A user who may see a channel with <see cref="ChannelVisibility.Selected"/>.</summary>
public sealed class ChannelMember
{
    public Guid ChannelId { get; set; }

    public Guid UserId { get; set; }
}

/// <summary>A library a channel can play from, derived from its sources and fillers by <c>channel-schedule</c>.</summary>
public sealed class ChannelLibrary
{
    public Guid ChannelId { get; set; }

    public Guid LibraryId { get; set; }

    public bool IsClipLibrary { get; set; }
}

public sealed class ScheduleBlock : Entity
{
    public const int MaxNameLength = 200;

    public Guid ChannelId { get; set; }

    public int Index { get; set; }

    public WeekDays Days { get; set; }

    public TimeOnly StartLocal { get; set; }

    public string? Name { get; set; }
}

public sealed class ScheduleEntry : Entity
{
    public const int MaxCustomTitleLength = 200;

    public Guid BlockId { get; set; }

    public int Index { get; set; }

    public ScheduleSourceKind SourceKind { get; set; }

    public Guid? SourceItemId { get; set; }

    public Guid? SourcePlaylistId { get; set; }

    public ScheduleOrder Order { get; set; }

    public SchedulePlayMode PlayMode { get; set; }

    public int? Count { get; set; }

    public int? DurationMinutes { get; set; }

    public TimeOnly? FixedStartLocal { get; set; }

    /// <summary>Other content programs of this entry that must play before an item of a <c>Random</c> entry repeats.</summary>
    public int? MinRepeatDistance { get; set; }

    public string? CustomTitle { get; set; }

    public bool KeepMultiPartTogether { get; set; }
}

/// <summary>Where a <see cref="ScheduleEntry"/> continues, keyed by the entry.</summary>
public sealed class SourcePosition
{
    public Guid EntryId { get; set; }

    public int Round { get; set; }

    public int Index { get; set; }

    public long RoundSeed { get; set; }

    /// <summary>
    /// When the current round started (UTC). A Chronological or Shuffle round holds exactly the items with
    /// <c>Item.CreatedAt &lt;= RoundStartedAt</c>, so an item added during a round plays from the next one on.
    /// </summary>
    public DateTimeOffset RoundStartedAt { get; set; }

    public DateTimeOffset UpdatedAt { get; set; }
}

public sealed class FillerPreset : Entity, IVersioned
{
    public const int MaxNameLength = 200;

    public Guid OwnerUserId { get; set; }

    public string Name { get; set; } = "";

    public FillerRole Role { get; set; }

    public FillerCondition Condition { get; set; }

    public MidRollMode? MidRollMode { get; set; }

    public int? IntervalMinutes { get; set; }

    public int MinSpacingMinutes { get; set; } = 8;

    public int ClipCount { get; set; } = 1;

    public FillerOrder Order { get; set; }

    public Guid? ClipLibraryId { get; set; }

    public string? ClipTag { get; set; }

    public DateTimeOffset CreatedAt { get; set; }

    public DateTimeOffset UpdatedAt { get; set; }

    public long Version { get; set; }
}

/// <summary>A filler preset used by a channel, channel-wide when <see cref="BlockId"/> is null.</summary>
public sealed class ChannelFiller : Entity
{
    public Guid ChannelId { get; set; }

    public FillerRole Role { get; set; }

    public Guid FillerPresetId { get; set; }

    public Guid? BlockId { get; set; }
}

/// <summary>
/// A materialized program, a cache rebuilt from blocks, entries and positions. The id is a <c>long</c> identity, an
/// exception to the GUIDv7 rule, because programs are inserted in order and the API id must stay below 2^53.
/// </summary>
public sealed class ChannelProgram
{
    public const int MaxTitleLength = 300;

    public long Id { get; set; }

    public Guid ChannelId { get; set; }

    public DateTimeOffset StartsAt { get; set; }

    public DateTimeOffset EndsAt { get; set; }

    public Guid? ItemId { get; set; }

    public Guid? MediaVersionId { get; set; }

    public long InPointTicks { get; set; }

    public long OutPointTicks { get; set; }

    public ProgramRole Role { get; set; }

    public Guid? EntryId { get; set; }

    /// <summary>Assigned per channel by the engine, equal for a content program and its fillers; not a reference to <see cref="Id"/>.</summary>
    public long GroupId { get; set; }

    public string Title { get; set; } = "";
}

/// <summary>A chapter of a file, ticks relative to the start of that file. <c>long</c> identity like <see cref="ChannelProgram"/>.</summary>
public sealed class MediaChapter
{
    public const int MaxTitleLength = 512;

    public long Id { get; set; }

    public Guid MediaFileId { get; set; }

    public int Index { get; set; }

    public long StartTicks { get; set; }

    public long EndTicks { get; set; }

    public string? Title { get; set; }
}

/// <summary>A tag of a clip item, lower case.</summary>
public sealed class ClipTag
{
    public const int MaxTagLength = 100;

    public Guid ItemId { get; set; }

    public string Tag { get; set; } = "";

    public ClipTagSource Source { get; set; }
}

/// <summary>
/// The audio track a channel plays for one item (D143), resolved by <c>ChannelAudioRule</c> in both playback modes.
/// <see cref="StreamIndex"/> is the embedded stream index of the primary file; <see cref="Language"/> (normalized),
/// <see cref="Title"/> and <see cref="Channels"/> describe the track so the pin survives a rescan that moves the index.
/// </summary>
public sealed class ChannelAudioPin : Entity
{
    public const int MaxLanguageLength = 35;

    public const int MaxTitleLength = 300;

    /// <summary>The pin list of a channel has no paging.</summary>
    public const int MaxPerChannel = 1000;

    public Guid ChannelId { get; set; }

    public Guid ItemId { get; set; }

    public int StreamIndex { get; set; }

    public string? Language { get; set; }

    public string? Title { get; set; }

    public int? Channels { get; set; }

    public DateTimeOffset CreatedAt { get; set; }

    public DateTimeOffset UpdatedAt { get; set; }
}

public enum ChannelVisibility
{
    Private,
    AllUsers,
    Selected,
}

/// <summary>Playback of a channel; <see cref="Default"/> follows <see cref="ServerSettings.LiveTvDefaultPlayback"/>.</summary>
public enum ChannelPlayback
{
    Default,
    ClientStitching,
    LiveHls,
}

public enum LiveTvPlayback
{
    ClientStitching,
    LiveHls,
}

public enum LiveTvCreators
{
    Admins,
    AdminsAndAllowed,
}

public enum ChannelSubtitleRule
{
    Off,
    Forced,
    Language,
}

public enum LogoPosition
{
    TopLeft,
    TopRight,
    BottomLeft,
    BottomRight,
}

public enum LogoMode
{
    Always,
    Intermittent,
}

public enum ScheduleSourceKind
{
    Movie,
    Episode,
    Season,
    Show,
    Playlist,
}

public enum ScheduleOrder
{
    Chronological,
    Shuffle,
    Random,
}

public enum SchedulePlayMode
{
    One,
    Count,
    Duration,
    Flood,
}

public enum FillerRole
{
    PreRoll,
    MidRoll,
    PostRoll,
    Tail,
    Fallback,
    Ident,
}

public enum ProgramRole
{
    Content,
    PreRoll,
    MidRoll,
    PostRoll,
    Tail,
    Fallback,
    Ident,
}

public enum FillerCondition
{
    Always,
    KindChange,
    SeriesChange,
}

public enum MidRollMode
{
    Chapters,
    Interval,
}

public enum FillerOrder
{
    Shuffle,
    Random,
    Chronological,
}

public enum ClipTagSource
{
    Folder,
    Manual,
}

/// <summary>Role of a <see cref="PlaybackSession"/>: a preloaded session counts against no limit until it is promoted.</summary>
public enum PlaybackSessionRole
{
    Normal,
    Live,
    Preloaded,
}

/// <summary>Days of a <see cref="ScheduleBlock"/>, stored as an int bit mask.</summary>
[Flags]
public enum WeekDays
{
    None = 0,
    Monday = 1,
    Tuesday = 2,
    Wednesday = 4,
    Thursday = 8,
    Friday = 16,
    Saturday = 32,
    Sunday = 64,
}
