using System.Text.RegularExpressions;
using Snugshelf.Core.Items.Kinds;

namespace Snugshelf.Streaming.LiveTv.Schedule.Engine.Sequencer;

/// <summary>
/// Multi-part episodes (decision Q2): consecutive series entries (<see cref="ItemKindRole.SeriesEntry"/>, D165) of one season whose titles are equal after removing a trailing
/// part marker form one unit. Markers are <c>(1)</c>, <c>(I)</c>, <c>Part 1</c>, <c>Pt. 2</c>, <c>Teil 1</c>; roman numerals
/// only in parentheses or after <c>Part</c>/<c>Pt.</c>/<c>Teil</c>, so "Episode I" and "Episode II" stay apart.
/// </summary>
internal static partial class MultiPartUnits
{
    public static IReadOnlyList<ContentUnit> Group(IReadOnlyList<SourceItem> items, bool keepTogether)
    {
        ArgumentNullException.ThrowIfNull(items);
        var units = new List<ContentUnit>(items.Count);
        List<SourceItem>? current = null;
        string? currentBase = null;
        foreach (var item in items)
        {
            var baseTitle = keepTogether ? BaseTitle(item) : null;
            if (current is not null && baseTitle is not null && currentBase is not null
                && SameSeason(current[^1], item) && string.Equals(baseTitle, currentBase, StringComparison.OrdinalIgnoreCase))
            {
                current.Add(item);
                continue;
            }
            if (current is not null)
                units.Add(new ContentUnit(current));
            current = [item];
            currentBase = baseTitle;
        }
        if (current is not null)
            units.Add(new ContentUnit(current));
        return units;
    }

    /// <summary>The title without its trailing part marker; null when the item is no series entry or has no marker.</summary>
    public static string? BaseTitle(SourceItem item)
    {
        ArgumentNullException.ThrowIfNull(item);
        if (item.Role != ItemKindRole.SeriesEntry)
            return null;
        var match = Marker().Match(item.Title);
        return match.Success ? match.Groups["base"].Value.Trim() : null;
    }

    private static bool SameSeason(SourceItem a, SourceItem b) =>
        a.ShowId is { } show && b.ShowId == show && a.Season is { } season && b.Season == season;

    [GeneratedRegex(@"^(?<base>.*?)[\s,:;\-]*(?:\((?:\d+|[IVXLC]+)\)|\b(?:Part|Pt\.|Teil)\s*(?:\d+|[IVXLC]+))\s*$",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex Marker();
}
