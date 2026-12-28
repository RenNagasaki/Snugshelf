using Snugshelf.Addons.Abstractions.LibraryTypes;

namespace Snugshelf.Addons.Video;

/// <summary>Every video file is one clip, extras and samples included; the anchor is the whole path, so two files never merge.</summary>
internal static class ClipPathParser
{
    public static ParsedPath? Parse(string relativePath)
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
        return new ParsedPath([new ParsedLevel(VideoKinds.Clip, title)], string.Join('/', segments));
    }
}
