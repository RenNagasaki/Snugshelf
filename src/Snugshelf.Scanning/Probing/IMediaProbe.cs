using Snugshelf.Core.Entities;

namespace Snugshelf.Scanning.Probing;

/// <summary>Analyse einer Mediendatei (ARCHITECTURE §5 Schritt 3). Echt: ffprobe, in Tests ein Fake.</summary>
public interface IMediaProbe
{
    /// <summary><c>null</c>, wenn die Datei nicht analysiert werden kann (kaputt, ffprobe fehlt). Der Scan legt sie trotzdem an.</summary>
    Task<ProbeResult?> ProbeAsync(string path, CancellationToken cancellationToken);
}

/// <summary>Werte für <c>MediaVersion</c> und ihre <c>MediaStream</c>s.</summary>
public sealed record ProbeResult(
    string? Container,
    long? Bitrate,
    int? Width,
    int? Height,
    string? VideoRange,
    TimeSpan? Runtime,
    IReadOnlyList<ProbedStream> Streams);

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
