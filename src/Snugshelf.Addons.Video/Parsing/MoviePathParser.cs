using Snugshelf.Addons.Abstractions.LibraryTypes;

namespace Snugshelf.Addons.Video;

/// <summary>Movies: several files of one movie in a folder are versions of one item, files with a part suffix parts of one version (D88).</summary>
internal static class MoviePathParser
{
    public static ParsedPath? Parse(string relativePath)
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

    /// <summary><c>null</c> with a <paramref name="part"/> when the suffix belongs to the title (<see cref="IsPart"/>).</summary>
    private static ParsedPath? Parse(string[] segments, string stem, int? part)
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
                // A movie folder (Plex, Jellyfin, Radarr, unpackers): the folder names the movie.
                movie = fromFolder with { ExternalIds = VideoNames.MergeIds(fromFolder.ExternalIds, fromFile.ExternalIds) };
                anchor = directory;
            }
            else
            {
                // A collecting folder without a year ("Movies/Action/Avatar (2009).mkv"): each file with a year is a movie.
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
        var item = new ParsedLevel(VideoKinds.Movie, movie.Title, movie.Year, externalIds: movie.ExternalIds);
        var stackKey = part is null ? null : directory + "/" + stem + Path.GetExtension(file).ToLowerInvariant();
        return new ParsedPath([item], anchor, version, part, stackKey);
    }

    /// <summary>The suffix belongs to the title when only the whole file name names the folder's movie ("Back to the Future Part 2").
    /// Without a movie folder a year must precede it, else "Title Part 2.mkv" would be a part of the movie "Title".</summary>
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

    /// <summary>Only when the file names the same movie, else its title would become the version.</summary>
    private static string? VersionName(string stem, NamePart fromFile, NamePart movie)
    {
        if (fromFile.Rest is null || VideoNames.IsDotted(stem))
            return null;
        if (fromFile.Year is not null && movie.Year is not null && fromFile.Year != movie.Year)
            return null;
        return VideoNames.Key(fromFile.Title, null) == VideoNames.Key(movie.Title, null) ? fromFile.Rest : null;
    }
}
