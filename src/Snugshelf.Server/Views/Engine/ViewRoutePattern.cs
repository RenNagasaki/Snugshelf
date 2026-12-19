using System.Text.RegularExpressions;

namespace Snugshelf.Server.Views.Engine;

/// <summary>
/// A route pattern of the view route table, matched against the path part of a <c>route</c> value: literal segments,
/// <c>{name}</c>, <c>{name:guid}</c> and a last <c>{*name}</c> that takes one or more remaining segments joined by
/// <c>/</c>. More literal segments win over fewer, a fixed length over a catch-all.
/// </summary>
public sealed partial class ViewRoutePattern
{
    private readonly Segment[] _segments;

    public ViewRoutePattern(string pattern)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(pattern);
        Text = pattern;
        var parts = pattern.Split('/');
        _segments = new Segment[parts.Length];
        for (var i = 0; i < parts.Length; i++)
        {
            var part = parts[i];
            if (ParameterPattern().Match(part) is { Success: true } parameter)
            {
                var catchAll = parameter.Groups["star"].Success;
                var constraint = parameter.Groups["constraint"].Success ? parameter.Groups["constraint"].Value : null;
                if (catchAll && i != parts.Length - 1)
                    throw new ArgumentException($"A catch-all parameter is the last segment: '{pattern}'.", nameof(pattern));
                if (constraint is not (null or "guid"))
                    throw new ArgumentException($"Unknown route constraint '{constraint}' in '{pattern}'.", nameof(pattern));
                _segments[i] = new Segment(null, parameter.Groups["name"].Value, constraint == "guid", catchAll);
            }
            else if (RouteString.IsSegment(part))
            {
                _segments[i] = new Segment(part, null, false, false);
            }
            else
            {
                throw new ArgumentException($"'{part}' is no literal segment or parameter in '{pattern}'.", nameof(pattern));
            }
        }

        if (_segments.Select(s => s.Parameter).OfType<string>().GroupBy(n => n, StringComparer.Ordinal).Any(g => g.Count() > 1))
            throw new ArgumentException($"A parameter name repeats in '{pattern}'.", nameof(pattern));
    }

    public string Text { get; }

    /// <summary>Literal segments; the higher, the more specific.</summary>
    public int LiteralCount => _segments.Count(s => s.Literal is not null);

    public bool HasCatchAll => _segments[^1].CatchAll;

    /// <summary>The shape two patterns may not share: literals kept, parameter names dropped.</summary>
    public string Shape => string.Join('/', _segments.Select(s => s.Literal ?? (s.CatchAll ? "{*}" : s.Guid ? "{:guid}" : "{}")));

    /// <summary>The parameter values of <paramref name="segments"/>, or <c>null</c> when they do not match.</summary>
    public IReadOnlyDictionary<string, string>? Match(IReadOnlyList<string> segments)
    {
        ArgumentNullException.ThrowIfNull(segments);
        var values = new Dictionary<string, string>(StringComparer.Ordinal);
        for (var i = 0; i < _segments.Length; i++)
        {
            var segment = _segments[i];
            if (segment.CatchAll)
            {
                if (segments.Count <= i)
                    return null;
                values[segment.Parameter!] = string.Join('/', segments.Skip(i));
                return values;
            }
            if (i >= segments.Count)
                return null;
            if (segment.Literal is { } literal)
            {
                if (!string.Equals(literal, segments[i], StringComparison.Ordinal))
                    return null;
                continue;
            }
            if (segment.Guid && !Guid.TryParseExact(segments[i], "D", out _))
                return null;
            values[segment.Parameter!] = segments[i];
        }

        return segments.Count == _segments.Length ? values : null;
    }

    public override string ToString() => Text;

    [GeneratedRegex(@"^\{(?<star>\*)?(?<name>[A-Za-z][A-Za-z0-9_]*)(:(?<constraint>[a-z]+))?\}$", RegexOptions.CultureInvariant)]
    private static partial Regex ParameterPattern();

    private sealed record Segment(string? Literal, string? Parameter, bool Guid, bool CatchAll);
}
