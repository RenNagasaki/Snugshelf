using System.Globalization;

namespace Snugshelf.Streaming.LiveTv.Runs;

/// <summary>
/// The one place of the live HLS URL forms (LIVE_TV "Stream URL forms"), relative to the base like <c>MediaPaths</c>.
/// Kept here instead of <c>MediaPaths</c> because Core was frozen during M6. The viewer token is a path segment, so the
/// playlists can name inits and segments relative to the playlist.
/// </summary>
public static class LivePaths
{
    public static string Playlist(Guid channelId, string token, string profile) => $"{Live(channelId, token)}/{Escape(profile)}/live.m3u8";

    public static string Init(Guid channelId, string token, string profile, string initHash) =>
        $"{Live(channelId, token)}/{Escape(profile)}/{Escape(initHash)}/init.mp4";

    public static string Segment(Guid channelId, string token, string profile, long sequence) =>
        $"{Live(channelId, token)}/{Escape(profile)}/seg/{sequence.ToString(CultureInfo.InvariantCulture)}.m4s";

    public static string ShiftPlaylist(Guid channelId, string token, string rev) => $"{Live(channelId, token)}/shift/{Escape(rev)}/live.m3u8";

    public static string ShiftInit(Guid channelId, string token, string rev, string initHash) =>
        $"{Live(channelId, token)}/shift/{Escape(rev)}/{Escape(initHash)}/init.mp4";

    public static string ShiftSegment(Guid channelId, string token, string rev, long sequence) =>
        $"{Live(channelId, token)}/shift/{Escape(rev)}/seg/{sequence.ToString(CultureInfo.InvariantCulture)}.m4s";

    /// <summary>Init URI as a playlist names it, relative to the playlist of the same stream.</summary>
    public static string RelativeInit(string initHash) => $"{Escape(initHash)}/init.mp4";

    /// <summary>Segment URI as a playlist names it, relative to the playlist of the same stream.</summary>
    public static string RelativeSegment(long sequence) => $"seg/{sequence.ToString(CultureInfo.InvariantCulture)}.m4s";

    private static string Live(Guid channelId, string token) => $"api/v1/live/{channelId}/{Escape(token)}";

    private static string Escape(string value) => Uri.EscapeDataString(value);
}
