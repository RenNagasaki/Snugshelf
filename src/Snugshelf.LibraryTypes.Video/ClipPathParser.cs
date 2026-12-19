using Snugshelf.Core.Entities;
using Snugshelf.Core.Libraries;

namespace Snugshelf.LibraryTypes.Video;

/// <summary>
/// Clips libraries: every video file is one top-level clip, extras, samples and part suffixes included. Only system
/// and hidden folders are skipped. The anchor is the whole path, so two files never merge into one clip.
/// </summary>
internal static class ClipPathParser
{
    public static ParsedMediaPath? Parse(string relativePath)
    {
        var segments = VideoNames.Segments(relativePath);
        if (segments.Length == 0)
            return null;
        var file = segments[^1];
        if (!VideoNames.IsVideo(file))
            return null;
        for (var i = 0; i < segments.Length - 1; i++)
        {
            if (VideoNames.IsSystemFolder(segments[i]))
                return null;
        }
        var stem = Path.GetFileNameWithoutExtension(file);
        var title = VideoNames.CleanTitle(stem, dotted: true);
        if (title.Length == 0)
            title = stem;
        return new ParsedMediaPath([new ParsedItem(VideoKinds.Clip, title)], string.Join('/', segments));
    }
}
