using System.Collections.Frozen;
using System.Globalization;
using Snugshelf.Core.Entities;
using Snugshelf.Core.Playback;

namespace Snugshelf.Streaming.Decision;

/// <summary>
/// Feste Regeln für Profil, Bittiefe und Level einer Videospur (M3 Welle 1, Review B-4). Das Geräteprofil nennt je Codec
/// nur <c>maxLevel</c> und HDR, keine Profile und keine Bittiefe (Befund an Welle 0, Vorschlag <c>VideoCodecProfile.Profiles</c>).
/// Deshalb gilt für alle Clients die Tabelle der breit dekodierbaren Profile: H.264 nur 8 Bit (Baseline bis High; High 10
/// dekodiert kein gängiger Browser), HEVC Main und Main 10, AV1 Main, VP9 Profile 0 und 2. Leeres Profil, leere Bittiefe
/// oder leeres Level = unbekannt = passend (Bestand vor <c>AddStreamVideoDetails</c>).
/// </summary>
public static class VideoSupport
{
    private static readonly FrozenDictionary<string, FrozenSet<string>> Profiles = new Dictionary<string, FrozenSet<string>>(StringComparer.Ordinal)
    {
        [VideoCodecs.H264] = Set("Baseline", "Constrained Baseline", "Main", "High", "Progressive High", "Constrained High"),
        [VideoCodecs.Hevc] = Set("Main", "Main 10", "Main Still Picture"),
        [VideoCodecs.Av1] = Set("Main"),
        [VideoCodecs.Vp9] = Set("Profile 0", "Profile 2"),
    }.ToFrozenDictionary(StringComparer.Ordinal);

    private static readonly FrozenDictionary<string, int> MaxBitDepth = new Dictionary<string, int>(StringComparer.Ordinal)
    {
        [VideoCodecs.H264] = 8,
        [VideoCodecs.Hevc] = 10,
        [VideoCodecs.Av1] = 10,
        [VideoCodecs.Vp9] = 10,
    }.ToFrozenDictionary(StringComparer.Ordinal);

    /// <summary>Profil und Bittiefe dekodierbar? Unbekannt = ja.</summary>
    public static bool ProfileSupported(string codec, MediaStream video)
    {
        ArgumentNullException.ThrowIfNull(video);
        if (video.BitDepth is { } depth && MaxBitDepth.TryGetValue(codec, out var max) && depth > max)
            return false;
        if (string.IsNullOrWhiteSpace(video.Profile) || !Profiles.TryGetValue(codec, out var known))
            return true;
        return known.Contains(video.Profile.Trim());
    }

    /// <summary>
    /// Level der Quelle ≤ <c>maxLevel</c> des Geräts (Text wie <c>5.1</c>)? ffprobe zählt H.264 in Zehnteln (<c>41</c> = 4.1),
    /// HEVC in Dreißigsteln (<c>153</c> = 5.1). Andere Codecs, leere oder unlesbare Werte = passend.
    /// </summary>
    public static bool LevelSupported(string codec, MediaStream video, string? maxLevel)
    {
        ArgumentNullException.ThrowIfNull(video);
        if (video.Level is not { } level || level <= 0 || string.IsNullOrWhiteSpace(maxLevel)
            || !decimal.TryParse(maxLevel.Trim(), NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var max))
            return true;
        decimal? actual = codec switch
        {
            VideoCodecs.H264 => level / 10m,
            VideoCodecs.Hevc => level / 30m,
            _ => null,
        };
        return actual is not { } value || value <= max;
    }

    /// <summary>Dynamikumfang aus <c>MediaVersion.VideoRange</c> im Vokabular (<see cref="VideoRanges"/>), sonst <c>null</c>.</summary>
    public static string? Range(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
            return null;
        var lower = value.Trim().ToLowerInvariant();
        return VideoRanges.All.Contains(lower) ? lower : null;
    }

    private static FrozenSet<string> Set(params string[] values) => values.ToFrozenSet(StringComparer.OrdinalIgnoreCase);
}
