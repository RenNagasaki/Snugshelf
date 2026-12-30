using System.Globalization;
using Snugshelf.Addons.Abstractions.Metadata;

namespace Snugshelf.Addons.Nfo;

/// <summary>
/// Local metadata next to the media files (convention of Kodi, Jellyfin, Sonarr and Radarr): NFO files and images such as
/// <c>poster.jpg</c>, <c>fanart.jpg</c>, <c>&lt;file&gt;-thumb.jpg</c>, <c>season01-poster.jpg</c>.
/// </summary>
internal static class LocalFiles
{
    private static readonly string[] ImageExtensions = [".jpg", ".jpeg", ".png", ".webp"];

    /// <summary>Movie: <c>&lt;file&gt;.nfo</c>, else <c>movie.nfo</c> in the folder, and the images of the folder.</summary>
    public static async Task<MetadataResult> MovieAsync(string filePath, CancellationToken cancellationToken)
    {
        var folder = Path.GetDirectoryName(filePath)!;
        var stem = Path.GetFileNameWithoutExtension(filePath);
        var result = await NfoReader.TryReadAsync(Path.Combine(folder, stem + ".nfo"), cancellationToken).ConfigureAwait(false)
            ?? await NfoReader.TryReadAsync(Path.Combine(folder, "movie.nfo"), cancellationToken).ConfigureAwait(false);
        return WithLocalImages(result,
            FindImage(MetadataImageKinds.Poster, folder, stem + "-poster", "poster", "folder", "cover"),
            FindImage(MetadataImageKinds.Backdrop, folder, stem + "-fanart", "fanart", "backdrop", "background"),
            FindImage(MetadataImageKinds.Logo, folder, stem + "-clearlogo", "clearlogo", "logo"));
    }

    /// <summary>Show: <c>tvshow.nfo</c> and the images in the show folder.</summary>
    public static async Task<MetadataResult> ShowAsync(string showFolder, CancellationToken cancellationToken) =>
        WithLocalImages(await NfoReader.TryReadAsync(Path.Combine(showFolder, "tvshow.nfo"), cancellationToken).ConfigureAwait(false),
            FindImage(MetadataImageKinds.Poster, showFolder, "poster", "folder", "cover"),
            FindImage(MetadataImageKinds.Backdrop, showFolder, "fanart", "backdrop", "background"),
            FindImage(MetadataImageKinds.Logo, showFolder, "clearlogo", "logo"));

    /// <summary>Season: <c>seasonNN-poster</c> in the show folder, then <c>poster</c> in the season folder.</summary>
    public static async Task<MetadataResult> SeasonAsync(string showFolder, string? seasonFolder, int season, CancellationToken cancellationToken)
    {
        var result = seasonFolder is null ? null
            : await NfoReader.TryReadAsync(Path.Combine(seasonFolder, "season.nfo"), cancellationToken).ConfigureAwait(false);
        var name = season == 0 ? "season-specials" : "season" + season.ToString("00", CultureInfo.InvariantCulture);
        return WithLocalImages(result,
            FindImage(MetadataImageKinds.Poster, showFolder, name + "-poster"),
            seasonFolder is null || seasonFolder == showFolder ? null : FindImage(MetadataImageKinds.Poster, seasonFolder, "poster", "folder"));
    }

    /// <summary>Episode: <c>&lt;file&gt;.nfo</c> and <c>&lt;file&gt;-thumb</c>.</summary>
    public static async Task<MetadataResult> EpisodeAsync(string filePath, CancellationToken cancellationToken)
    {
        var folder = Path.GetDirectoryName(filePath)!;
        var stem = Path.GetFileNameWithoutExtension(filePath);
        return WithLocalImages(await NfoReader.TryReadAsync(Path.Combine(folder, stem + ".nfo"), cancellationToken).ConfigureAwait(false),
            FindImage(MetadataImageKinds.Thumb, folder, stem + "-thumb", stem));
    }

    /// <summary>Local images before all URLs: a <c>&lt;thumb&gt;</c> of an NFO file is foreign data.</summary>
    private static MetadataResult WithLocalImages(MetadataResult? result, params ReadOnlySpan<MetadataImage?> local)
    {
        result ??= new MetadataResult();
        var images = new List<MetadataImage>();
        foreach (var image in local)
        {
            if (image is not null)
                images.Add(image);
        }
        return result with { Images = [.. images, .. result.Images] };
    }

    private static MetadataImage? FindImage(string kind, string folder, params ReadOnlySpan<string> stems)
    {
        foreach (var stem in stems)
        {
            foreach (var extension in ImageExtensions)
            {
                var path = Path.Combine(folder, stem + extension);
                if (File.Exists(path))
                    return Path.IsPathFullyQualified(path) ? new MetadataImage(kind, localPath: path) : null;
            }
        }
        return null;
    }
}
