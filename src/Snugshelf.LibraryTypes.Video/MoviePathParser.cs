using Snugshelf.Core.Entities;
using Snugshelf.Core.Libraries;

namespace Snugshelf.LibraryTypes.Video;

/// <summary>
/// Filme (ARCHITECTURE §5): <c>Titel (Jahr)/Titel (Jahr) - 4K.mkv</c>, <c>{tmdb-12345}</c>, Radarr-Namen
/// (<c>Titel (Jahr) Bluray-1080p.mkv</c>) und Release-Namen aus Entpackern. Mehrere Dateien desselben Films in einem
/// Ordner sind Versionen eines Items.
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
        var stem = Path.GetFileNameWithoutExtension(file);
        if (VideoNames.IsIgnored(segments, stem))
            return null;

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

        var version = VersionName(stem, fromFile, movie);
        var item = new ParsedItem(ItemKind.Movie, movie.Title, movie.Year,
            ExternalIds: movie.ExternalIds.Count > 0 ? movie.ExternalIds : null);
        return new ParsedMediaPath([item], anchor, version);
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
