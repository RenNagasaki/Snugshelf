using System.Globalization;
using System.Text.RegularExpressions;
using Snugshelf.Core.Entities;
using Snugshelf.Metadata.Providers;

namespace Snugshelf.Metadata.Providers.Nfo;

/// <summary>
/// Lokale Metadaten neben den Mediendateien (Konvention von Kodi, Jellyfin, Sonarr, Radarr): NFO und Bilder wie
/// <c>poster.jpg</c>, <c>fanart.jpg</c>, <c>&lt;datei&gt;-thumb.jpg</c>, <c>season01-poster.jpg</c>.
/// </summary>
public static partial class LocalFiles
{
    private static readonly string[] ImageExtensions = [".jpg", ".jpeg", ".png", ".webp"];

    /// <summary>Film: <c>&lt;datei&gt;.nfo</c>, sonst <c>movie.nfo</c> im Ordner, dazu die Bilder des Ordners.</summary>
    public static async Task<MetadataRecord> MovieAsync(string filePath, CancellationToken cancellationToken)
    {
        var folder = Path.GetDirectoryName(filePath)!;
        var stem = Path.GetFileNameWithoutExtension(filePath);
        var record = await NfoReader.TryReadAsync(Path.Combine(folder, stem + ".nfo"), cancellationToken).ConfigureAwait(false)
            ?? await NfoReader.TryReadAsync(Path.Combine(folder, "movie.nfo"), cancellationToken).ConfigureAwait(false)
            ?? new MetadataRecord();
        AddImage(record, ImageKind.Poster, folder, stem + "-poster", "poster", "folder", "cover");
        AddImage(record, ImageKind.Backdrop, folder, stem + "-fanart", "fanart", "backdrop", "background");
        AddImage(record, ImageKind.Logo, folder, stem + "-clearlogo", "clearlogo", "logo");
        return Local(record);
    }

    /// <summary>Serie: <c>tvshow.nfo</c> und Bilder im Serienordner.</summary>
    public static async Task<MetadataRecord> ShowAsync(string showFolder, CancellationToken cancellationToken)
    {
        var record = await NfoReader.TryReadAsync(Path.Combine(showFolder, "tvshow.nfo"), cancellationToken).ConfigureAwait(false) ?? new MetadataRecord();
        AddImage(record, ImageKind.Poster, showFolder, "poster", "folder", "cover");
        AddImage(record, ImageKind.Backdrop, showFolder, "fanart", "backdrop", "background");
        AddImage(record, ImageKind.Logo, showFolder, "clearlogo", "logo");
        return Local(record);
    }

    /// <summary>Staffel: <c>seasonNN-poster</c> im Serienordner oder <c>poster</c> im Staffelordner.</summary>
    public static async Task<MetadataRecord> SeasonAsync(string showFolder, string? seasonFolder, int season, CancellationToken cancellationToken)
    {
        var record = (seasonFolder is null ? null
            : await NfoReader.TryReadAsync(Path.Combine(seasonFolder, "season.nfo"), cancellationToken).ConfigureAwait(false)) ?? new MetadataRecord();
        var name = season == 0 ? "season-specials" : "season" + season.ToString("00", CultureInfo.InvariantCulture);
        AddImage(record, ImageKind.Poster, showFolder, name + "-poster");
        if (seasonFolder is not null && seasonFolder != showFolder)
            AddImage(record, ImageKind.Poster, seasonFolder, "poster", "folder");
        return Local(record);
    }

    /// <summary>Episode: <c>&lt;datei&gt;.nfo</c> und <c>&lt;datei&gt;-thumb</c>.</summary>
    public static async Task<MetadataRecord> EpisodeAsync(string filePath, CancellationToken cancellationToken)
    {
        var folder = Path.GetDirectoryName(filePath)!;
        var stem = Path.GetFileNameWithoutExtension(filePath);
        var record = await NfoReader.TryReadAsync(Path.Combine(folder, stem + ".nfo"), cancellationToken).ConfigureAwait(false) ?? new MetadataRecord();
        AddImage(record, ImageKind.Thumb, folder, stem + "-thumb", stem);
        return Local(record);
    }

    /// <summary>Serienordner: der häufigste Ordner der Episoden, ein Staffelordner zählt als sein Elternordner.</summary>
    public static string? ShowFolder(IEnumerable<string> episodeFiles) =>
        episodeFiles.Select(f => Path.GetDirectoryName(f)).OfType<string>()
            .Select(d => IsSeasonFolder(d) ? Path.GetDirectoryName(d) ?? d : d)
            .GroupBy(d => d, StringComparer.Ordinal).OrderByDescending(g => g.Count()).ThenBy(g => g.Key, StringComparer.Ordinal)
            .Select(g => g.Key).FirstOrDefault();

    public static bool IsSeasonFolder(string folder) => SeasonFolder().IsMatch(Path.GetFileName(folder));

    /// <summary>Lokale Bilder vor allen URLs (NFO-<c>&lt;thumb&gt;</c> sind fremde Daten, TMDB kommt danach).</summary>
    private static MetadataRecord Local(MetadataRecord record)
    {
        var local = record.Images.Where(i => i.LocalPath is not null).ToList();
        var remote = record.Images.Where(i => i.LocalPath is null).ToList();
        record.Images.Clear();
        record.Images.AddRange(local);
        record.Images.AddRange(remote);
        return record;
    }

    private static void AddImage(MetadataRecord record, ImageKind kind, string folder, params string[] stems)
    {
        foreach (var stem in stems)
        {
            foreach (var extension in ImageExtensions)
            {
                var path = Path.Combine(folder, stem + extension);
                if (File.Exists(path))
                {
                    record.Images.Add(new ImageCandidate(kind, LocalPath: path));
                    return;
                }
            }
        }
    }

    [GeneratedRegex(@"^(season|staffel|series)[\s._-]*\d+$|^specials$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex SeasonFolder();
}
