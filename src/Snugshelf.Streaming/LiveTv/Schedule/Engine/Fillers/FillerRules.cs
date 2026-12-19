using System.Globalization;
using Snugshelf.Core.Entities;
using Snugshelf.Core.Items.Kinds;

namespace Snugshelf.Streaming.LiveTv.Schedule.Engine.Fillers;

/// <summary>Conditions, mid-roll break positions and default titles of the filler planner (work package Scope "Fillers").</summary>
public static class FillerRules
{
    public const int MaxTitleLength = 300;

    /// <summary>
    /// Whether a filler with <paramref name="condition"/> plays between <paramref name="previous"/> and
    /// <paramref name="current"/>. A missing side holds; <c>SeriesChange</c> compares shows, a movie differs from every other item.
    /// </summary>
    public static bool Holds(FillerCondition condition, SourceItem? previous, SourceItem? current)
    {
        if (condition == FillerCondition.Always || previous is null || current is null)
            return true;
        if (condition == FillerCondition.KindChange)
            return previous.Kind != current.Kind;
        return previous.ShowId is { } before && current.ShowId is { } after
            ? before != after
            : previous.ItemId != current.ItemId;
    }

    /// <summary>
    /// Break positions (ms on the version axis) of a mid-roll rule: chapter starts, or every <c>IntervalMinutes</c> when
    /// the mode is <c>Interval</c> or the item has no chapters. A break needs <c>MinSpacingMinutes</c> after the content
    /// start or the previous break and before the content end.
    /// </summary>
    public static IReadOnlyList<long> MidRollBreaks(FillerRule rule, SourceItem content)
    {
        ArgumentNullException.ThrowIfNull(rule);
        ArgumentNullException.ThrowIfNull(content);
        var runtime = content.RuntimeMs;
        IEnumerable<long> candidates;
        if (rule.MidRollMode != MidRollMode.Interval && content.ChapterStartsMs.Count > 0)
            candidates = content.ChapterStartsMs.Order();
        else if (rule.IntervalMinutes is > 0 and var minutes)
            candidates = Interval(minutes * 60_000L, runtime);
        else
            return [];
        var spacing = Math.Max(0, rule.MinSpacingMinutes) * 60_000L;
        var breaks = new List<long>();
        var last = 0L;
        foreach (var position in candidates)
        {
            if (position <= last || position >= runtime)
                continue;
            if (position - last < spacing || runtime - position < spacing)
                continue;
            breaks.Add(position);
            last = position;
        }
        return breaks;
    }

    /// <summary>The title of a program playing <paramref name="item"/> without a custom title: a series entry (D165) with series title and numbers as <c>{show} - S{ss}E{ee} - {episode}</c>, else the item title.</summary>
    public static string DefaultTitle(SourceItem item)
    {
        ArgumentNullException.ThrowIfNull(item);
        return DefaultTitle(item.Role, item.Title, item.ShowTitle, item.Season, item.Episode);
    }

    /// <summary><see cref="DefaultTitle(SourceItem)"/> for callers that read the item fields without a <see cref="SourceItem"/>.</summary>
    public static string DefaultTitle(ItemKindRole? role, string itemTitle, string? showTitle, int? season, int? episode)
    {
        ArgumentNullException.ThrowIfNull(itemTitle);
        var title = (role, showTitle, season, episode) is (ItemKindRole.SeriesEntry, { } show, { } s, { } e)
            ? string.Create(CultureInfo.InvariantCulture, $"{show} - S{s:00}E{e:00} - {itemTitle}")
            : itemTitle;
        return title.Length > MaxTitleLength ? title[..MaxTitleLength] : title;
    }

    private static IEnumerable<long> Interval(long step, long runtime)
    {
        for (var position = step; position < runtime; position += step)
            yield return position;
    }
}
