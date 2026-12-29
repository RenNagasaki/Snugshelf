namespace Snugshelf.Addons.YouTube;

/// <summary>The operations of the server this addon answers (<c>contributes.legacyOperations</c>), also the <c>source</c> and <c>call</c> names of its views.</summary>
internal static class YouTubeOperations
{
    public const string GetYouTubeSettings = "getYouTubeSettings";
    public const string SetYouTubeSettings = "setYouTubeSettings";
    public const string GetYouTubeAccount = "getYouTubeAccount";
    public const string StartYouTubeAccountLink = "startYouTubeAccountLink";
    public const string UnlinkYouTubeAccount = "unlinkYouTubeAccount";
    public const string YouTubeOAuthCallback = "youTubeOAuthCallback";
    public const string GetYouTubeLibrary = "getYouTubeLibrary";
    public const string ListYouTubeSubscriptions = "listYouTubeSubscriptions";
    public const string SetYouTubeChannelBell = "setYouTubeChannelBell";
    public const string ListYouTubeChannelUploads = "listYouTubeChannelUploads";
    public const string ListYouTubeVideos = "listYouTubeVideos";
    public const string ListYouTubePlaylists = "listYouTubePlaylists";
    public const string GetYouTubePlaylist = "getYouTubePlaylist";
    public const string GetYouTubeVideo = "getYouTubeVideo";
    public const string GetNextYouTubeVideo = "getNextYouTubeVideo";
    public const string SetYouTubeVideoState = "setYouTubeVideoState";
}
