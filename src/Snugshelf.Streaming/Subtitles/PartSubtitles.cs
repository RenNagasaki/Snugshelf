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
    /// <summary>
    /// Spur <paramref name="streamId"/> (aus Teil 1) über alle <paramref name="parts"/>, Pfade vom Aufrufer geprüft.
    /// ASS (D134): parts whose headers differ fail with <see cref="PartSubtitles.Incompatible"/>.
    /// </summary>
    Task<SubtitleFile> GetAsync(Guid streamId, IReadOnlyList<SubtitlePart> parts, CancellationToken cancellationToken,
        SubtitleOutput output = SubtitleOutput.WebVtt);
}

/// <summary>
/// Ergebnis unter <c>{Paths:Cache}/subtitles/parts-{streamId}-{hash}.vtt|.ass</c> (Hash über Pfade und mtimes aller Quellen),
/// damit räumt <c>subtitle-cache</c> es mit auf. Schreiben über eine temporäre Datei und <c>rename</c>.
/// </summary>
public sealed partial class PartSubtitles(ISubtitleCache cache, SnugshelfSettings settings) : IPartSubtitles
{
    /// <summary>Error of an ASS merge whose parts differ in resolution, layout or styles (the endpoint answers 404).</summary>
    public const string Incompatible = "parts incompatible";

    private static readonly string[] MergeKeys =
        ["PlayResX", "PlayResY", "LayoutResX", "LayoutResY", "ScaledBorderAndShadow", "WrapStyle", "YCbCr Matrix"];

    public async Task<SubtitleFile> GetAsync(Guid streamId, IReadOnlyList<SubtitlePart> parts, CancellationToken cancellationToken,
        SubtitleOutput output = SubtitleOutput.WebVtt)
    {
        ArgumentNullException.ThrowIfNull(parts);
        var root = Path.Combine(settings.Paths.Cache, "subtitles");
        var target = Path.Combine(root, $"parts-{streamId:N}-{Fingerprint(parts)}{SubtitleCache.Extension(output)}");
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
                var converted = await cache.GetAsync(source, cancellationToken, output).ConfigureAwait(false);
                if (converted.Path is null)
                    return converted;
                pieces.Add((await File.ReadAllTextAsync(converted.Path, cancellationToken).ConfigureAwait(false), offset));
            }
            var (_, duration) = await KeyframeIndex.ProbeFormatAsync(part.MediaPath, cancellationToken).ConfigureAwait(false);
            offset += duration;
        }

        var merged = output == SubtitleOutput.Ass ? MergeAss(pieces) : Merge(pieces);
        if (merged is null)
            return SubtitleFile.Fail(Incompatible);
        Directory.CreateDirectory(root);
        var temp = target + "." + Guid.NewGuid().ToString("N") + ".tmp";
        await File.WriteAllTextAsync(temp, merged, cancellationToken).ConfigureAwait(false);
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

    /// <summary>
    /// Merges ASS scripts (D134), the events of each script shifted by its offset (seconds): header and other sections of
    /// the first script, <c>Dialogue:</c> and <c>Comment:</c> lines of all, <c>[Fonts]</c>/<c>[Graphics]</c> of all
    /// (first entry per name wins). <c>null</c> when resolution, layout, styles or the event format differ.
    /// </summary>
    public static string? MergeAss(IEnumerable<(string Ass, double Offset)> pieces)
    {
        ArgumentNullException.ThrowIfNull(pieces);
        var scripts = pieces.Select(p => (Script: AssScript.Parse(p.Ass), p.Offset)).ToList();
        if (scripts.Count == 0)
            return null;
        var first = scripts[0].Script;
        var format = first.EventFormat;
        if (scripts.Skip(1).Any(p => !SameLayout(first, p.Script)))
            return null;
        var start = AssScript.IndexOf(format, "Start");
        var end = AssScript.IndexOf(format, "End");
        if (start < 0 || end < 0)
            return null;

        var events = new List<string>();
        foreach (var (script, offset) in scripts)
        {
            var shift = TimeSpan.FromSeconds(offset);
            foreach (var line in script.Section(AssScript.Events)?.Lines ?? [])
            {
                if (AssScript.ParseEvent(line, format.Count) is not { } entry || entry.Fields.Count <= Math.Max(start, end))
                    continue;
                if (ParseAssTime(entry.Fields[start]) is not { } from || ParseAssTime(entry.Fields[end]) is not { } to)
                    return null;
                var fields = entry.Fields.ToArray();
                fields[start] = FormatAssTime(from + shift);
                fields[end] = FormatAssTime(to + shift);
                events.Add($"{entry.Kind}: {string.Join(',', fields)}");
            }
        }

        var output = new StringBuilder();
        foreach (var section in first.Sections)
        {
            if (IsAttachmentSection(section.Name))
                continue;
            output.Append('[').Append(section.Name).Append("]\n");
            if (string.Equals(section.Name, AssScript.Events, StringComparison.OrdinalIgnoreCase))
            {
                output.Append("Format: ").Append(string.Join(", ", format)).Append('\n');
                foreach (var line in events)
                    output.Append(line).Append('\n');
                output.Append('\n');
                continue;
            }
            foreach (var line in TrimTrailingEmpty(section.Lines))
                output.Append(line).Append('\n');
            output.Append('\n');
        }
        foreach (var name in new[] { AssScript.Fonts, AssScript.Graphics })
        {
            var entries = scripts.SelectMany(p => AttachmentEntries(p.Script.Section(name))).DistinctBy(e => e.Name, StringComparer.Ordinal).ToList();
            if (entries.Count == 0)
                continue;
            output.Append('[').Append(name).Append("]\n");
            foreach (var entry in entries)
            {
                foreach (var line in entry.Lines)
                    output.Append(line).Append('\n');
            }
            output.Append('\n');
        }
        return output.ToString();
    }

    private static bool SameLayout(AssScript first, AssScript other) =>
        MergeKeys.All(key => string.Equals(first.Info(key), other.Info(key), StringComparison.OrdinalIgnoreCase))
        && first.Styles?.Name == other.Styles?.Name
        && Normalized(first.Styles?.Lines).SequenceEqual(Normalized(other.Styles?.Lines), StringComparer.Ordinal)
        && first.EventFormat.SequenceEqual(other.EventFormat, StringComparer.OrdinalIgnoreCase);

    private static IEnumerable<string> Normalized(IReadOnlyList<string>? lines) =>
        (lines ?? []).Select(l => l.Trim()).Where(l => l.Length > 0 && !l.StartsWith(';'));

    private static IEnumerable<string> TrimTrailingEmpty(IReadOnlyList<string> lines)
    {
        var count = lines.Count;
        while (count > 0 && string.IsNullOrWhiteSpace(lines[count - 1]))
            count--;
        return lines.Take(count);
    }

    private static bool IsAttachmentSection(string name) =>
        string.Equals(name, AssScript.Fonts, StringComparison.OrdinalIgnoreCase) || string.Equals(name, AssScript.Graphics, StringComparison.OrdinalIgnoreCase);

    /// <summary>Entries of a <c>[Fonts]</c>/<c>[Graphics]</c> section: a <c>fontname:</c>/<c>filename:</c> line and its data lines.</summary>
    private static List<(string Name, List<string> Lines)> AttachmentEntries(AssSection? section)
    {
        var entries = new List<(string Name, List<string> Lines)>();
        foreach (var line in section?.Lines ?? [])
        {
            if (line.Trim().Length == 0)
                continue;
            var colon = line.IndexOf(':', StringComparison.Ordinal);
            var key = colon > 0 ? line[..colon].Trim() : string.Empty;
            if (key.Equals("fontname", StringComparison.OrdinalIgnoreCase) || key.Equals("filename", StringComparison.OrdinalIgnoreCase))
                entries.Add((line[(colon + 1)..].Trim(), [line]));
            else if (entries.Count > 0)
                entries[^1].Lines.Add(line);
        }
        return entries;
    }

    /// <summary>ASS time <c>H:MM:SS.cc</c>.</summary>
    private static TimeSpan? ParseAssTime(string value)
    {
        var parts = value.Trim().Split(':');
        if (parts.Length != 3
            || !int.TryParse(parts[0], NumberStyles.None, CultureInfo.InvariantCulture, out var hours)
            || !int.TryParse(parts[1], NumberStyles.None, CultureInfo.InvariantCulture, out var minutes)
            || !decimal.TryParse(parts[2], NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var seconds))
            return null;
        return new TimeSpan(hours, minutes, 0) + TimeSpan.FromMilliseconds((double)(seconds * 1000));
    }

    private static string FormatAssTime(TimeSpan value)
    {
        var centiseconds = (long)Math.Round(value.TotalMilliseconds / 10, MidpointRounding.AwayFromZero);
        var (hours, rest) = Math.DivRem(centiseconds, 360_000);
        var (minutes, rest2) = Math.DivRem(rest, 6_000);
        var (seconds, cs) = Math.DivRem(rest2, 100);
        return string.Create(CultureInfo.InvariantCulture, $"{hours}:{minutes:00}:{seconds:00}.{cs:00}");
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
