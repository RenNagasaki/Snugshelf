using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using Snugshelf.Core.Items;
using Snugshelf.Core.LiveTv;

namespace Snugshelf.Data.LiveTv;

/// <summary>A media file of a clip as <see cref="ClipRules.TagSourcePath"/> sees it: absolute path, its library folder, missing state.</summary>
public sealed record ClipFile(string Path, string FolderPath, DateTimeOffset? MissingSince);

/// <summary>
/// Rules of clips libraries shared by scan, metadata, items API and the library type: the library default age rating,
/// the effective rating of a clip and the folder tags derived from its path.
/// </summary>
public static class ClipRules
{
    public const string DefaultAgeRatingKey = "DefaultAgeRating";

    /// <summary>The default age rating of a clips library, or null when absent, not an integer stage or the JSON is invalid.</summary>
    public static int? DefaultAgeRating(string? settingsJson)
    {
        if (string.IsNullOrWhiteSpace(settingsJson))
            return null;
        try
        {
            return DefaultAgeRating(JsonNode.Parse(settingsJson) as JsonObject);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    /// <inheritdoc cref="DefaultAgeRating(string?)"/>
    public static int? DefaultAgeRating(JsonObject? settings)
    {
        if (settings?[DefaultAgeRatingKey] is not JsonValue value || value.GetValueKind() != JsonValueKind.Number)
            return null;
        return int.TryParse(value.ToJsonString(), NumberStyles.None, CultureInfo.InvariantCulture, out var age) && AgeRatingStages.IsValid(age)
            ? age
            : null;
    }

    /// <summary>A clip never inherits from a parent: its own rating, otherwise the library default.</summary>
    public static int? Effective(int? own, int? libraryDefault) => own ?? libraryDefault;

    /// <summary>Every folder segment of <paramref name="relativePath"/> (not the file name) as a normalized tag, distinct, ordinal.</summary>
    public static IReadOnlyList<string> FolderTags(string relativePath)
    {
        ArgumentNullException.ThrowIfNull(relativePath);
        var segments = relativePath.Replace('\\', '/').Split('/', StringSplitOptions.RemoveEmptyEntries);
        var tags = new SortedSet<string>(StringComparer.Ordinal);
        for (var i = 0; i < segments.Length - 1; i++)
        {
            if (ClipTags.Normalize(segments[i]) is { } tag)
                tags.Add(tag);
        }
        return [.. tags];
    }

    /// <summary>
    /// The path (relative to its folder, <c>/</c> separators) the folder tags of a clip come from: the ordinal smallest
    /// among present files, otherwise among all files. Null without a file means the derived tags are unknown.
    /// </summary>
    public static string? TagSourcePath(IEnumerable<ClipFile> files)
    {
        ArgumentNullException.ThrowIfNull(files);
        string? present = null;
        string? any = null;
        foreach (var file in files)
        {
            var relative = Relative(file);
            if (any is null || string.CompareOrdinal(relative, any) < 0)
                any = relative;
            if (file.MissingSince is null && (present is null || string.CompareOrdinal(relative, present) < 0))
                present = relative;
        }
        return present ?? any;
    }

    private static string Relative(ClipFile file)
    {
        var folder = file.FolderPath.Replace('\\', '/');
        var path = file.Path.Replace('\\', '/');
        return Path.GetRelativePath(folder, path).Replace('\\', '/');
    }
}
