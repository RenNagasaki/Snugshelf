namespace Snugshelf.Server.Views.Engine.Blocks;

/// <summary>Absolute external web pages a <c>handoff</c> may point to when a client lacks the engine (VIEWS.md 6.4).</summary>
public static class ExternalLinks
{
    /// <summary>The watch page of a YouTube video or trailer key.</summary>
    public static string YouTubeWatch(string videoKey)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(videoKey);
        return "https://www.youtube.com/watch?v=" + Uri.EscapeDataString(videoKey);
    }
}
