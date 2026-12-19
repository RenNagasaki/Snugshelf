using Snugshelf.Core.Entities;

namespace Snugshelf.Scanning.Probing;

/// <summary>Analyse einer Mediendatei (ARCHITECTURE §5 Schritt 3). Echt: ffprobe, in Tests ein Fake.</summary>
public interface IMediaProbe
{
    /// <summary><c>null</c>, wenn die Datei nicht analysiert werden kann (kaputt, ffprobe fehlt). Der Scan legt sie trotzdem an.</summary>
    Task<ProbeResult?> ProbeAsync(string path, CancellationToken cancellationToken);

    /// <summary>
    /// Probe with the reason of a failure. Implementations that can tell timeouts or a missing ffprobe apart must override it;
    /// the default treats every <c>null</c> of <see cref="ProbeAsync"/> as unreadable.
    /// </summary>
    async Task<ProbeAttempt> TryProbeAsync(string path, CancellationToken cancellationToken) =>
        await ProbeAsync(path, cancellationToken).ConfigureAwait(false) is { } result
            ? new ProbeAttempt(ProbeStatus.Ok, result)
            : new ProbeAttempt(ProbeStatus.Unreadable, null);
}

/// <summary>Outcome of one probe: <see cref="Unreadable"/> is final for the file, the others are not.</summary>
public enum ProbeStatus
{
    Ok,
    Unreadable,
    TimedOut,
    Unavailable,
}

/// <summary><see cref="Result"/> is set exactly when <see cref="Status"/> is <see cref="ProbeStatus.Ok"/>.</summary>
public sealed record ProbeAttempt(ProbeStatus Status, ProbeResult? Result);

/// <summary>Werte für <c>MediaVersion</c> und ihre <c>MediaStream</c>s.</summary>
public sealed record ProbeResult(
    string? Container,
    long? Bitrate,
    int? Width,
    int? Height,
    string? VideoRange,
    TimeSpan? Runtime,
    IReadOnlyList<ProbedStream> Streams,
    IReadOnlyList<ProbedChapter>? Chapters = null);

/// <summary>A chapter as ffprobe reports it, ticks relative to the start of the file; <c>null</c> and empty both mean none.</summary>
public sealed record ProbedChapter(int Index, long StartTicks, long EndTicks, string? Title);

/// <summary>
/// Eine Spur im Container. <see cref="Profile"/>, <see cref="Level"/>, <see cref="BitDepth"/> (M3 Welle 0b, B-4),
/// <see cref="Width"/> und <see cref="Height"/> (D88 Nachzug) nur bei Video, <see cref="SampleRate"/> (D88 Nachzug 2) nur bei Audio,
/// <see cref="FrameRate"/> (D89) nur bei Video.
/// </summary>
public sealed record ProbedStream(
    int Index,
    MediaStreamType Type,
    string? Codec,
    string? Language,
    string? Title,
    int? Channels,
    bool IsDefault,
    bool IsForced,
    string? Profile = null,
    int? Level = null,
    int? BitDepth = null,
    int? Width = null,
    int? Height = null,
    int? SampleRate = null,
    double? FrameRate = null);
