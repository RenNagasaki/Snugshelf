using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using Snugshelf.Core.Configuration;
using Snugshelf.Core.Entities;
using Snugshelf.Core.Playback;
using Snugshelf.Streaming.Transcoding;

namespace Snugshelf.Streaming.Subtitles;

/// <summary>Ein Teil für <see cref="IPartSubtitles"/>: Mediendatei (für die Länge) und die Spur darin, <c>null</c> = keine.</summary>
public sealed record SubtitlePart(string MediaPath, SubtitleSource? Source);

/// <summary>
/// Untertitel einer mehrteiligen Version (D88) als eine WebVTT-Datei: Jeder Teil wird einzeln über
/// <see cref="ISubtitleCache"/> umgewandelt, seine Zeiten um die Länge der Teile davor verschoben (dieselben Längen wie
/// die Concat-Liste, ffprobe <c>format.duration</c>). Ein Teil ohne Gegenstück bleibt ohne Untertitel.
/// </summary>
public interface IPartSubtitles
{
    /// <summary>Spur <paramref name="streamId"/> (aus Teil 1) über alle <paramref name="parts"/>, Pfade vom Aufrufer geprüft.</summary>
    Task<SubtitleFile> GetAsync(Guid streamId, IReadOnlyList<SubtitlePart> parts, CancellationToken cancellationToken);
}

/// <summary>
/// Ergebnis unter <c>{Paths:Cache}/subtitles/parts-{streamId}-{hash}.vtt</c> (Hash über Pfade und mtimes aller Quellen),
/// damit räumt <c>subtitle-cache</c> es mit auf. Schreiben über eine temporäre Datei und <c>rename</c>.
/// </summary>
public sealed partial class PartSubtitles(ISubtitleCache cache, SnugshelfSettings settings) : IPartSubtitles
{
    public async Task<SubtitleFile> GetAsync(Guid streamId, IReadOnlyList<SubtitlePart> parts, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(parts);
        var root = Path.Combine(settings.Paths.Cache, "subtitles");
        var target = Path.Combine(root, $"parts-{streamId:N}-{Fingerprint(parts)}.vtt");
        if (File.Exists(target))
            return SubtitleFile.Ok(target);

        var pieces = new List<(string Vtt, double Offset)>();
        var offset = 0d;
        foreach (var part in parts)
        {
            if (!File.Exists(part.MediaPath))
                return SubtitleFile.Fail("source missing");
            if (part.Source is { } source)
            {
                var converted = await cache.GetAsync(source, cancellationToken).ConfigureAwait(false);
                if (converted.Path is null)
                    return converted;
                pieces.Add((await File.ReadAllTextAsync(converted.Path, cancellationToken).ConfigureAwait(false), offset));
            }
            var (_, duration) = await KeyframeIndex.ProbeFormatAsync(part.MediaPath, cancellationToken).ConfigureAwait(false);
            offset += duration;
        }

        Directory.CreateDirectory(root);
        var temp = target + "." + Guid.NewGuid().ToString("N") + ".tmp";
        await File.WriteAllTextAsync(temp, Merge(pieces), cancellationToken).ConfigureAwait(false);
        File.Move(temp, target, overwrite: true);
        return SubtitleFile.Ok(target);
    }

    /// <summary>
    /// Fügt WebVTT-Dateien zusammen, die Cues jeder Datei um ihren Versatz (Sekunden) verschoben. Kopf, <c>NOTE</c>,
    /// <c>STYLE</c> und <c>REGION</c> fallen weg, Cue-Einstellungen hinter der Zeitangabe bleiben.
    /// </summary>
    public static string Merge(IEnumerable<(string Vtt, double Offset)> pieces)
    {
        ArgumentNullException.ThrowIfNull(pieces);
        var output = new StringBuilder("WEBVTT\n");
        foreach (var (vtt, offset) in pieces)
        {
            var shift = TimeSpan.FromSeconds(offset);
            foreach (var block in Blocks().Split(vtt.Replace("\r\n", "\n", StringComparison.Ordinal).Trim()))
            {
                var lines = block.Split('\n');
                var timing = Array.FindIndex(lines, l => l.Contains("-->", StringComparison.Ordinal));
                if (timing < 0 || Timing().Match(lines[timing]) is not { Success: true } m)
                    continue;
                lines[timing] = $"{Format(Parse(m.Groups["from"].Value) + shift)} --> {Format(Parse(m.Groups["to"].Value) + shift)}{m.Groups["rest"].Value}";
                output.Append('\n').Append(string.Join('\n', lines)).Append('\n');
            }
        }
        return output.ToString();
    }

    private static string Fingerprint(IReadOnlyList<SubtitlePart> parts)
    {
        var text = new StringBuilder();
        foreach (var part in parts)
        {
            text.Append(part.MediaPath).Append('|').Append(Ticks(part.MediaPath)).Append('|');
            if (part.Source is { } source)
                text.Append(source.StreamId.ToString("N")).Append('|').Append(source.Path).Append('|').Append(Ticks(source.Path));
            text.Append('\n');
        }
        return Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(text.ToString())))[..16];
    }

    private static string Ticks(string path) =>
        File.Exists(path) ? File.GetLastWriteTimeUtc(path).Ticks.ToString("x", CultureInfo.InvariantCulture) : "-";

    private static TimeSpan Parse(string value)
    {
        // hh:mm:ss.mmm oder mm:ss.mmm (WebVTT)
        var parts = value.Split(':');
        var seconds = double.Parse(parts[^1], CultureInfo.InvariantCulture);
        var minutes = int.Parse(parts[^2], CultureInfo.InvariantCulture);
        var hours = parts.Length > 2 ? int.Parse(parts[0], CultureInfo.InvariantCulture) : 0;
        return new TimeSpan(hours, minutes, 0) + TimeSpan.FromSeconds(seconds);
    }

    private static string Format(TimeSpan value) =>
        string.Create(CultureInfo.InvariantCulture, $"{(int)value.TotalHours:00}:{value.Minutes:00}:{value.Seconds:00}.{value.Milliseconds:000}");

    [GeneratedRegex(@"\n\s*\n")]
    private static partial Regex Blocks();

    [GeneratedRegex(@"^\s*(?<from>(?:\d+:)?\d{2}:\d{2}\.\d{3})\s+-->\s+(?<to>(?:\d+:)?\d{2}:\d{2}\.\d{3})(?<rest>.*)$")]
    private static partial Regex Timing();

    /// <summary>
    /// Teile für <see cref="IPartSubtitles.GetAsync"/> aus einer Version: je Teil das Gegenstück von
    /// <paramref name="stream"/> (<see cref="MediaParts.Counterpart"/>), Pfade unverändert aus der DB.
    /// </summary>
    public static IReadOnlyList<SubtitlePart> PartsOf(MediaVersion version, MediaStream stream)
    {
        ArgumentNullException.ThrowIfNull(version);
        ArgumentNullException.ThrowIfNull(stream);
        return [.. MediaParts.Ordered(version).Select(part => MediaParts.Counterpart(stream, part) is { } counterpart
            ? new SubtitlePart(part.Path, SubtitleSource.Of(counterpart, counterpart.ExternalPath ?? part.Path, VideoOf(part)))
            : new SubtitlePart(part.Path, null))];
    }

    private static MediaStream? VideoOf(MediaFile file) =>
        file.Streams.Where(s => s.Type == MediaStreamType.Video && s.ExternalPath is null).MinBy(s => s.Index);
}
