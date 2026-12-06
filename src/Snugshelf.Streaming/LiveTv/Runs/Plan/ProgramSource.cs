using Snugshelf.Core.Entities;
using Snugshelf.Core.LiveTv;

namespace Snugshelf.Streaming.LiveTv.Runs;

/// <summary>
/// What one program process plays, filled by the runtime from the program row and its media version. No
/// <see cref="Parts"/> = slate (no item, missing file, or a source FFmpeg cannot open). <see cref="InPoint"/> is the
/// position of <see cref="StartsAt"/> on the version timeline (for a multi-part version the timeline of the parts list).
/// <see cref="AudioPin"/> is the channel's pin of the item (D143), <c>null</c> without one.
/// </summary>
public sealed record ProgramSource(
    long ProgramId,
    ProgramRole Role,
    DateTimeOffset StartsAt,
    DateTimeOffset EndsAt,
    TimeSpan InPoint,
    IReadOnlyList<ProgramPart> Parts,
    ProgramVideo? Video,
    IReadOnlyList<ProgramAudio> Audio,
    IReadOnlyList<ProgramSubtitle> Subtitles,
    AudioPinRef? AudioPin = null)
{
    public bool IsSlate => Parts.Count == 0;

    public bool HasAudio => Audio.Count > 0;

    public static ProgramSource Slate(long programId, ProgramRole role, DateTimeOffset startsAt, DateTimeOffset endsAt) =>
        new(programId, role, startsAt, endsAt, TimeSpan.Zero, [], null, [], []);
}

/// <summary>A file of the version in playing order; <see cref="Duration"/> and <see cref="StartTime"/> (<c>format.start_time</c>) in seconds.</summary>
public sealed record ProgramPart(string Path, double Duration, double StartTime = 0);

/// <summary>
/// The video stream of the source (absolute stream index). <see cref="SampleAspect"/> as ffprobe writes it
/// (<c>32:27</c>); <see cref="VideoRange"/> of the version (<c>sdr</c>, <c>hdr10</c>, ...).
/// </summary>
public sealed record ProgramVideo(int Index, int? Width, int? Height, string? SampleAspect, string? VideoRange);

/// <summary>An embedded audio stream of the source (absolute stream index); <see cref="Title"/> and <see cref="Channels"/> resolve a pin.</summary>
public sealed record ProgramAudio(int Index, string? Language, bool Default, string? Title = null, int? Channels = null)
{
    public AudioCandidate Candidate => new(Index, Language, Title, Channels, Default);
}

/// <summary>
/// A subtitle stream. Embedded: <see cref="Index"/> is the absolute stream index. External: <see cref="ExternalPath"/>,
/// <see cref="ExternalStreamIndex"/> = the track inside that file (a VobSub <c>.idx</c>), and for an image file of a
/// multi-part version <see cref="PartPaths"/> = its counterpart per part when every part has one. An embedded text
/// subtitle of a multi-part version needs the merged WebVTT file as <see cref="ExternalPath"/> (libass reads no list).
/// </summary>
public sealed record ProgramSubtitle(
    int Index,
    string? Language,
    bool Forced,
    bool Default,
    bool Image,
    string? ExternalPath = null,
    int? ExternalStreamIndex = null,
    IReadOnlyList<string>? PartPaths = null)
{
    public bool External => ExternalPath is not null;
}

/// <summary>The channel rules a program process applies (<see cref="Channel"/> columns).</summary>
public sealed record ChannelRules(
    string? AudioLanguage,
    ChannelSubtitleRule SubtitleRule,
    string? SubtitleLanguage,
    LogoPosition LogoPosition,
    LogoMode LogoMode)
{
    public static ChannelRules Of(Channel channel)
    {
        ArgumentNullException.ThrowIfNull(channel);
        return new(channel.AudioLanguage, channel.SubtitleRule, channel.SubtitleLanguage, channel.LogoPosition, channel.LogoMode);
    }
}
