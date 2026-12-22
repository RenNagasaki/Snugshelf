namespace Snugshelf.Core.Integrations.Registries;

/// <summary>
/// The extension points a service row serves (<c>ExternalService.Points</c>, decision 14 of plan
/// <c>m8-ext-requests-managers</c>): a comma-separated subset in the canonical order request backend, media manager.
/// The values equal the contract's point names.
/// </summary>
public static class ServicePoints
{
    public const string RequestBackend = "request-backend";

    public const string MediaManager = "media-manager";

    public const char Separator = ',';

    /// <summary>Every point in canonical order.</summary>
    public static IReadOnlyList<string> All { get; } = [RequestBackend, MediaManager];

    public static bool IsPoint(string? value) => value is RequestBackend or MediaManager;

    /// <summary>The known points of a stored value; unknown parts and blanks are dropped.</summary>
    public static IReadOnlySet<string> Parse(string? stored)
    {
        var points = new HashSet<string>(StringComparer.Ordinal);
        if (string.IsNullOrEmpty(stored))
            return points;
        foreach (var part in stored.Split(Separator, StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries))
        {
            if (IsPoint(part))
                points.Add(part);
        }
        return points;
    }

    /// <summary>The stored form of <paramref name="points"/>: known points only, each once, in canonical order.</summary>
    public static string Format(IEnumerable<string> points)
    {
        ArgumentNullException.ThrowIfNull(points);
        var set = points.ToHashSet(StringComparer.Ordinal);
        return string.Join(Separator, All.Where(set.Contains));
    }

    public static bool Has(string? stored, string point) => Parse(stored).Contains(point);
}
