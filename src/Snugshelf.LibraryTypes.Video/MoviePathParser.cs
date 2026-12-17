using Snugshelf.Core.Entities;
using Snugshelf.Core.Libraries;

namespace Snugshelf.LibraryTypes.Video;

/// <summary>
/// Filme (ARCHITECTURE §5): <c>Titel (Jahr)/Titel (Jahr) - 4K.mkv</c>, <c>{tmdb-12345}</c>, Radarr-Namen
/// (<c>Titel (Jahr) Bluray-1080p.mkv</c>) und Release-Namen aus Entpackern. Mehrere Dateien desselben Films in einem
/// Ordner sind Versionen eines Items, Dateien mit Teil-Angabe (<c>- cd1</c>, <c>.part2</c>) Teile einer Version (D88).
/// </summary>
internal static class MoviePathParser
{
    public static ParsedMediaPath? Parse(string relativePath)
    {
        var segments = VideoNames.Segments(relativePath);
        if (segments.Length == 0)
            return null;
        var file = segments[^1];
        if (!VideoNames.IsVideo(file))
            return null;
        var fullStem = Path.GetFileNameWithoutExtension(file);
        if (VideoNames.IsIgnored(segments, fullStem))
            return null;
        var (stem, part) = VideoNames.SplitPart(fullStem);
        if (part is not null && Parse(segments, stem, part) is { } stacked)
            return stacked;
        return Parse(segments, fullStem, null);
    }

    /// <summary>Mit <paramref name="part"/> <c>null</c>, wenn die Teil-Angabe zum Titel gehört (<see cref="IsPart"/>).</summary>
    private static ParsedMediaPath? Parse(string[] segments, string stem, int? part)
    {
        var file = segments[^1];
        var directory = string.Join('/', segments[..^1]);
        var fromFile = VideoNames.ParseName(stem);
        NamePart movie;
        string anchor;
        if (segments.Length >= 2)
        {
            var fromFolder = VideoNames.ParseName(segments[^2]);
            if (fromFolder.Year is not null || fromFolder.ExternalIds.Count > 0 || fromFile.Year is null)
            {
                // Film-Ordner (Plex, Jellyfin, Radarr, Entpacker-Ordner): der Ordner ist der Film.
                movie = fromFolder with { ExternalIds = VideoNames.MergeIds(fromFolder.ExternalIds, fromFile.ExternalIds) };
                anchor = directory;
            }
            else
            {
                // Sammelordner ohne Jahr („Filme/Action/Avatar (2009).mkv“): jede Datei mit Jahr ist ein eigener Film.
                movie = fromFile;
                anchor = directory + "|" + VideoNames.Key(fromFile.Title, fromFile.Year);
            }
        }
        else
        {
            movie = fromFile;
            anchor = "|" + VideoNames.Key(fromFile.Title, fromFile.Year);
        }
        if (movie.Title.Length == 0)
            return null;
        if (part is not null && !IsPart(file, fromFile, movie, fromFolder: anchor == directory))
            return null;

        var version = VersionName(stem, fromFile, movie);
        var item = new ParsedItem(VideoKinds.Movie, movie.Title, movie.Year,
            ExternalIds: movie.ExternalIds.Count > 0 ? movie.ExternalIds : null);
        var stackKey = part is null ? null : directory + "/" + stem + Path.GetExtension(file).ToLowerInvariant();
        return new ParsedMediaPath([item], anchor, version, part, stackKey);
    }

    /// <summary>
    /// Die Teil-Angabe gehört zum Titel, wenn erst der ganze Dateiname den Film des Ordners nennt („Back to the Future
    /// Part 2.mkv“ im Ordner „Back to the Future Part 2 (1989)“). Ohne Film-Ordner braucht der Name vor der Angabe ein Jahr,
    /// sonst würde „Titel Part 2.mkv“ ein Teil des Films „Titel“.
    /// </summary>
    private static bool IsPart(string file, NamePart fromFile, NamePart movie, bool fromFolder)
    {
        if (!fromFolder)
            return fromFile.Year is not null;
        var wanted = VideoNames.Key(movie.Title, null);
        if (VideoNames.Key(fromFile.Title, null) == wanted)
            return true;
        var whole = VideoNames.ParseName(Path.GetFileNameWithoutExtension(file));
        return VideoNames.Key(whole.Title, null) != wanted;
    }

    /// <summary>Versionsname nur aus dem Dateinamen und nur, wenn er denselben Film nennt (sonst wäre der Titel die Version).</summary>
    private static string? VersionName(string stem, NamePart fromFile, NamePart movie)
    {
        if (fromFile.Rest is null || VideoNames.IsDotted(stem))
            return null;
        if (fromFile.Year is not null && movie.Year is not null && fromFile.Year != movie.Year)
            return null;
        return VideoNames.Key(fromFile.Title, null) == VideoNames.Key(movie.Title, null) ? fromFile.Rest : null;
    }
}
