using System.Globalization;
using Snugshelf.Core.Entities;
using Snugshelf.Core.Playback;

namespace Snugshelf.Streaming.Decision;

/// <summary>
/// Regeln für Profil, Bittiefe und Level einer Videospur (M3 Welle 1, Review B-4, D87). Profile und Bittiefe nennt das
/// Geräteprofil je Codec (<see cref="VideoCodecProfile.Profiles"/>, <see cref="VideoCodecProfile.MaxBitDepth"/>), fehlen sie,
/// gilt die Tabelle der breit dekodierbaren Profile (<see cref="VideoProfiles.Default"/>). Leeres Profil, leere Bittiefe
/// oder leeres Level (auch <c>0</c> aus <c>stream-details</c>) = unbekannt = passend.
/// </summary>
public static class VideoSupport
{
    /// <summary>Profil und Bittiefe dekodierbar? Unbekannt = ja.</summary>
    public static bool ProfileSupported(string codec, MediaStream video, VideoCodecProfile? device = null)
    {
        ArgumentNullException.ThrowIfNull(video);
        var maxDepth = device?.MaxBitDepth ?? (VideoProfiles.DefaultMaxBitDepth.TryGetValue(codec, out var max) ? max : (int?)null);
        if (video.BitDepth is { } depth && maxDepth is { } limit && depth > limit)
            return false;
        if (string.IsNullOrWhiteSpace(video.Profile))
            return true;
        var profile = video.Profile.Trim();
        if (device?.Profiles is { } listed)
            return listed.Any(p => string.Equals(p, profile, StringComparison.OrdinalIgnoreCase));
        return !VideoProfiles.Default.TryGetValue(codec, out var known) || known.Contains(profile);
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
}
