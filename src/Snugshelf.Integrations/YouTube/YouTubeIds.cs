using System.Text.RegularExpressions;

namespace Snugshelf.Integrations.YouTube;

/// <summary>Shapes of YouTube ids: channels (<c>UC</c> + 22), videos (11) and playlists.</summary>
public static partial class YouTubeIds
{
    public static bool IsChannelId(string? value) => value is not null && ChannelIdPattern().IsMatch(value);

    public static bool IsVideoId(string? value) => value is not null && VideoIdPattern().IsMatch(value);

    public static bool IsPlaylistId(string? value) => value is not null && PlaylistIdPattern().IsMatch(value);

    [GeneratedRegex("^UC[A-Za-z0-9_-]{22}$", RegexOptions.CultureInvariant)]
    private static partial Regex ChannelIdPattern();

    [GeneratedRegex("^[A-Za-z0-9_-]{11}$", RegexOptions.CultureInvariant)]
    private static partial Regex VideoIdPattern();

    [GeneratedRegex("^[A-Za-z0-9_-]{2,64}$", RegexOptions.CultureInvariant)]
    private static partial Regex PlaylistIdPattern();
}
