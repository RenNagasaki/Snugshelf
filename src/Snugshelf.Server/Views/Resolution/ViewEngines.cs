namespace Snugshelf.Server.Views.Resolution;

/// <summary>A native engine of VIEWS.md 6.3 as the server hands over to it.</summary>
/// <param name="Type">Engine type, for example <c>video-player</c>.</param>
/// <param name="Version">The engine version the server's hand-over params are written for.</param>
/// <param name="NeedsWebEngine">The engine shows web content, so it needs <c>capabilities.webEngine</c>.</param>
/// <param name="HandoffWithoutWebEngine">Without a web engine the action becomes a hand-off to its web page; when false it is removed (trailers).</param>
public sealed record ViewEngine(string Type, int Version, bool NeedsWebEngine, bool HandoffWithoutWebEngine);

/// <summary>The engines of VIEWS.md 6.3, version 1.</summary>
public static class ViewEngines
{
    public const string DeviceCodeSignIn = "device-code-sign-in";
    public const string VideoPlayer = "video-player";
    public const string LivePlayer = "live-player";
    public const string YouTubeEmbed = "youtube-embed";
    public const string TrailerEmbed = "trailer-embed";
    public const string AudioPlayer = "audio-player";
    public const string PageReader = "page-reader";
    public const string EpubReader = "epub-reader";

    public static readonly IReadOnlyList<ViewEngine> All =
    [
        new(DeviceCodeSignIn, 1, NeedsWebEngine: false, HandoffWithoutWebEngine: true),
        new(VideoPlayer, 1, NeedsWebEngine: false, HandoffWithoutWebEngine: true),
        new(LivePlayer, 1, NeedsWebEngine: false, HandoffWithoutWebEngine: true),
        new(YouTubeEmbed, 1, NeedsWebEngine: true, HandoffWithoutWebEngine: true),
        new(TrailerEmbed, 1, NeedsWebEngine: true, HandoffWithoutWebEngine: false),
        new(AudioPlayer, 1, NeedsWebEngine: false, HandoffWithoutWebEngine: true),
        new(PageReader, 1, NeedsWebEngine: false, HandoffWithoutWebEngine: true),
        new(EpubReader, 1, NeedsWebEngine: false, HandoffWithoutWebEngine: true),
    ];

    /// <summary>The engine of <paramref name="type"/>, or <c>null</c> for a type outside 6.3.</summary>
    public static ViewEngine? Find(string type) => All.FirstOrDefault(e => string.Equals(e.Type, type, StringComparison.Ordinal));
}
