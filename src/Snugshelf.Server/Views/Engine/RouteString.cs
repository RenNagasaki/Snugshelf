using Microsoft.AspNetCore.WebUtilities;
using Microsoft.Extensions.Primitives;

namespace Snugshelf.Server.Views.Engine;

/// <summary>
/// A <c>route</c> value as a client sends it (VIEWS.md 2, 3 as amended by D163): a path of segments
/// (<c>library/0193.../shelf</c>) and the route's own query (<c>sort=title</c>), the whole URL-decoded once by the
/// request. A malformed value parses to <c>null</c> and answers 404 <c>view.not_found</c>.
/// </summary>
public sealed record RouteString(string Value, IReadOnlyList<string> Segments, IReadOnlyDictionary<string, StringValues> Query)
{
    public const int MaxLength = 2048;
    public const int MaxSegments = 16;
    public const int MaxSegmentLength = 200;

    public string Path => string.Join('/', Segments);

    public static RouteString? Parse(string? value)
    {
        if (string.IsNullOrEmpty(value) || value.Length > MaxLength)
            return null;
        var mark = value.IndexOf('?', StringComparison.Ordinal);
        var path = mark < 0 ? value : value[..mark];
        var segments = path.Split('/');
        if (segments.Length > MaxSegments || !segments.All(IsSegment))
            return null;
        if (mark < 0)
            return new RouteString(value, segments, new Dictionary<string, StringValues>(StringComparer.Ordinal));
        var query = value[(mark + 1)..];
        if (query.Length == 0 || query.Any(c => char.IsControl(c) || c == ' '))
            return null;
        return new RouteString(value, segments, new Dictionary<string, StringValues>(QueryHelpers.ParseQuery(query), StringComparer.Ordinal));
    }

    /// <summary>A path segment: 1 to 200 characters of ASCII letters, digits and <c>. _ ~ : -</c>, never <c>.</c> or <c>..</c>.</summary>
    public static bool IsSegment(string segment) =>
        segment is { Length: > 0 and <= MaxSegmentLength } and not ("." or "..")
        && segment.All(c => char.IsAsciiLetterOrDigit(c) || c is '.' or '_' or '~' or ':' or '-');
}
