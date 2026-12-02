using System.Collections.Frozen;
using Snugshelf.Core.Entities;

namespace Snugshelf.Core.Playback;

/// <summary>
/// Mehrteilige Versionen (D88, <c>cd1</c>/<c>cd2</c>): Reihenfolge der Teile, Vollständigkeit, gleiche Spuren und das
/// Gegenstück einer Spur in einem anderen Teil. Eine Stelle für Entscheidung, Transcode und Untertitel. Spuren und Spurwahl
/// kommen immer aus Teil 1, die übrigen Teile müssen dieselben eingebetteten Spuren in derselben Reihenfolge haben (der
/// Concat-Demuxer von FFmpeg ordnet sie nach Index zu).
/// </summary>
public static class MediaParts
{
    /// <summary>Mehr als eine Datei: wird verkettet abgespielt, nie Direct Play.</summary>
    public static bool IsMultiPart(MediaVersion version)
    {
        ArgumentNullException.ThrowIfNull(version);
        return version.Files.Count > 1;
    }

    /// <summary>Alle Dateien in Abspielreihenfolge: Teilnummer, dann Pfad (ordinal).</summary>
    public static IReadOnlyList<MediaFile> Ordered(MediaVersion version)
    {
        ArgumentNullException.ThrowIfNull(version);
        return [.. version.Files.OrderBy(f => f.PartNumber ?? 0).ThenBy(f => f.Path, StringComparer.Ordinal)];
    }

    /// <summary>
    /// Die Datei, aus der Spuren und Spurwahl stammen: Teil 1, bei einer Datei die erste vorhandene. <c>null</c>, wenn
    /// nichts abspielbar ist.
    /// </summary>
    public static MediaFile? Primary(MediaVersion version) =>
        IsMultiPart(version)
            ? Ordered(version).FirstOrDefault()
            : version.Files.Where(f => f.MissingSince is null).OrderBy(f => f.Path, StringComparer.Ordinal).FirstOrDefault();

    /// <summary>Spuren, aus denen ein Client wählen darf: bei Teilen nur die von Teil 1, sonst die aller vorhandenen Dateien.</summary>
    public static IReadOnlyList<MediaStream> SelectableStreams(MediaVersion version) =>
        IsMultiPart(version)
            ? Primary(version)?.Streams ?? []
            : [.. version.Files.Where(f => f.MissingSince is null).SelectMany(f => f.Streams)];

    /// <summary>
    /// The version playback takes when the client names none: among versions with a present file the highest
    /// (<c>Height</c>, then id), preferring a <see cref="Playable"/> one; otherwise the highest unplayable one, so the
    /// caller can report its <see cref="Problem"/>. <c>null</c> without any present file. Files must be loaded.
    /// </summary>
    public static MediaVersion? DefaultVersion(IEnumerable<MediaVersion> versions)
    {
        ArgumentNullException.ThrowIfNull(versions);
        var candidates = versions.Where(v => v.Files.Any(f => f.MissingSince is null))
            .OrderByDescending(v => v.Height ?? 0).ThenBy(v => v.Id).ToList();
        return candidates.FirstOrDefault(Playable) ?? candidates.FirstOrDefault();
    }

    /// <summary>Abspielbar: eine vorhandene Datei bzw. bei Teilen alle vorhanden und mit gleichen Spuren.</summary>
    public static bool Playable(MediaVersion version) =>
        IsMultiPart(version) ? Problem(version) is null : version.Files.Any(f => f.MissingSince is null);

    /// <summary>
    /// Fehlercode, warum die mehrteilige Version nicht abspielbar ist (<see cref="PlaybackErrors.PartsUnavailable"/>,
    /// <see cref="PlaybackErrors.PartsIncompatible"/>), sonst <c>null</c>. Bei einer Datei immer <c>null</c>.
    /// </summary>
    public static string? Problem(MediaVersion version)
    {
        if (!IsMultiPart(version))
            return null;
        var parts = Ordered(version);
        if (parts.Any(f => f.MissingSince is not null))
            return PlaybackErrors.PartsUnavailable;
        var layout = Layout(parts[0]);
        if (!parts.Skip(1).All(p => Layout(p).SequenceEqual(layout)))
            return PlaybackErrors.PartsIncompatible;
        // Abweichendes Audio, das sich hinter dem Concat-Demuxer nicht dekodieren lässt (D88 Nachzug 2).
        var audio = parts[0].Streams.Where(s => s.Type == MediaStreamType.Audio && s.ExternalPath is null);
        return audio.Any(a => AudioDiffers(version, a) && !SelfDescribing(a)) ? PlaybackErrors.PartsIncompatible : null;
    }

    /// <summary>
    /// Audio-Codecs, deren Frames Kanalzahl und Abtastrate selbst tragen (ffprobe-Namen). Nur sie dekodiert FFmpeg hinter
    /// dem Concat-Demuxer über einen Wechsel hinweg. AAC, Opus, Vorbis, FLAC und PCM hängen an den Parametern von Teil 1
    /// (Extradata bzw. Container), Teil 2 fällt dann aus (gemessen mit AAC 6 → 2 Kanäle, D88 Nachzug 2).
    /// </summary>
    private static readonly FrozenSet<string> SelfDescribingAudio =
        new[] { "ac3", "eac3", "dts", "mp3", "mp2" }.ToFrozenSet(StringComparer.OrdinalIgnoreCase);

    private static bool SelfDescribing(MediaStream audio) => audio.Codec is { } codec && SelfDescribingAudio.Contains(codec);

    /// <summary>
    /// Die Audiospur <paramref name="audio"/> aus Teil 1 hat in einem anderen Teil eine andere Kanalzahl oder Abtastrate
    /// (D88 Nachzug 2). Copy bräche (das fMP4-Init trägt nur eine Parameterliste), also neu kodieren mit festen Werten von
    /// Teil 1. Lässt sich der Codec über den Wechsel nicht dekodieren, ist die Version schon über <see cref="Problem"/>
    /// nicht abspielbar. Unbekannt (leer, <c>SampleRate = 0</c>) gilt als gleich. Bei einer Datei immer <c>false</c>.
    /// </summary>
    public static bool AudioDiffers(MediaVersion version, MediaStream audio)
    {
        ArgumentNullException.ThrowIfNull(version);
        ArgumentNullException.ThrowIfNull(audio);
        if (!IsMultiPart(version) || audio.Type != MediaStreamType.Audio || audio.ExternalPath is not null)
            return false;
        return Ordered(version).Skip(1).Any(part => Counterpart(audio, part) is { } other
            && !(Same(audio.Channels, other.Channels) && Same(Known(audio.SampleRate), Known(other.SampleRate))));
    }

    private static int? Known(int? value) => value is > 0 ? value : null;

    /// <summary>
    /// Die Videospuren der Teile unterscheiden sich in Breite, Höhe, Profil oder Bittiefe (D88 Nachzug). Abspielbar bleibt
    /// die Version, aber nur per Transcode: Der Decoder hinter dem Concat-Demuxer verträgt den Wechsel, Copy nicht (das
    /// fMP4-Init trägt nur eine Parameterliste). Ein unbekannter Wert (leer, Breite <c>0</c>) gilt als gleich: Teile eines
    /// Rips sind praktisch immer gleich, <c>stream-details</c> trägt den Bestand nach. Bei einer Datei immer <c>false</c>.
    /// </summary>
    public static bool VideoDiffers(MediaVersion version)
    {
        if (!IsMultiPart(version))
            return false;
        var parts = Ordered(version);
        var first = parts[0].Streams.Where(s => s.Type == MediaStreamType.Video && s.ExternalPath is null).ToList();
        foreach (var part in parts.Skip(1))
        {
            foreach (var video in first)
            {
                if (Counterpart(video, part) is { } other && !SameVideo(video, other))
                    return true;
            }
        }
        return false;
    }

    /// <summary>
    /// Feste Ausgabegröße für Transcode, wenn <see cref="VideoDiffers"/>: Breite und Höhe der Videospur von Teil 1
    /// (<c>null</c>, wenn unbekannt).
    /// </summary>
    public static (int Width, int Height)? FrameSize(MediaVersion version, int videoIndex)
    {
        var video = Primary(version)?.Streams.FirstOrDefault(s => s.ExternalPath is null && s.Index == videoIndex && s.Type == MediaStreamType.Video);
        return video is { Width: > 0 and var w, Height: > 0 and var h } ? (w, h) : null;
    }

    private static bool SameVideo(MediaStream a, MediaStream b) =>
        Same(a.Width is > 0 ? a.Width : null, b.Width is > 0 ? b.Width : null)
        && Same(a.Width is > 0 ? a.Height : null, b.Width is > 0 ? b.Height : null)
        && Same(a.BitDepth, b.BitDepth)
        && (a.Profile is null || b.Profile is null || string.Equals(a.Profile, b.Profile, StringComparison.OrdinalIgnoreCase));

    private static bool Same(int? a, int? b) => a is null || b is null || a == b;

    /// <summary>
    /// Die Spur in <paramref name="part"/>, die <paramref name="stream"/> aus Teil 1 entspricht: eingebettet über denselben
    /// Index (gleiche Spuren vorausgesetzt), extern über Sprache, Forced und Codec. <c>null</c> = der Teil hat keine.
    /// </summary>
    public static MediaStream? Counterpart(MediaStream stream, MediaFile part)
    {
        ArgumentNullException.ThrowIfNull(stream);
        ArgumentNullException.ThrowIfNull(part);
        if (stream.MediaFileId == part.Id)
            return stream;
        if (stream.ExternalPath is null)
            return part.Streams.FirstOrDefault(s => s.ExternalPath is null && s.Index == stream.Index && s.Type == stream.Type);
        return part.Streams.Where(s => s.ExternalPath is not null && s.Type == stream.Type)
            .OrderBy(s => s.Index)
            .FirstOrDefault(s => string.Equals(s.Language, stream.Language, StringComparison.OrdinalIgnoreCase)
                && s.IsForced == stream.IsForced && string.Equals(s.Codec, stream.Codec, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>
    /// Eingebettete Spuren als (Index, Art, Codec). Profil und Bittiefe zählen nicht: Sie fehlen im Bestand, bis
    /// <c>stream-details</c> sie nachträgt, und unterscheiden sich zwischen Teilen eines Rips praktisch nie.
    /// </summary>
    private static List<(int Index, MediaStreamType Type, string? Codec)> Layout(MediaFile file) =>
        [.. file.Streams.Where(s => s.ExternalPath is null).OrderBy(s => s.Index)
            .Select(s => (s.Index, s.Type, s.Codec?.ToLowerInvariant()))];
}
