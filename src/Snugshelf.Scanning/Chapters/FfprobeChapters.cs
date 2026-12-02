using System.Globalization;
using System.Text;
using System.Text.Json;
using Snugshelf.Core.Entities;
using Snugshelf.Scanning.Probing;

namespace Snugshelf.Scanning.Chapters;

/// <summary>
/// Maps the <c>chapters</c> array of <c>ffprobe -show_chapters</c> to <see cref="ProbedChapter"/>s: exact ticks from the
/// integer <c>start</c>/<c>end</c> and <c>time_base</c>, <c>start_time</c>/<c>end_time</c> only without a valid time base.
/// </summary>
internal static class FfprobeChapters
{
    public const int MaxChapters = 1000;

    private const long TicksPerSecond = 10_000_000;
    private const decimal MaxSeconds = 10_000_000m;
    private const long MaxTicks = (long)(MaxSeconds * TicksPerSecond);

    public static IReadOnlyList<ProbedChapter> Parse(JsonElement root, out int dropped)
    {
        dropped = 0;
        if (root.ValueKind != JsonValueKind.Object
            || !root.TryGetProperty("chapters", out var list)
            || list.ValueKind != JsonValueKind.Array)
            return [];

        var parsed = new List<(long Start, long End, string? Title)>();
        foreach (var chapter in list.EnumerateArray())
        {
            if (chapter.ValueKind == JsonValueKind.Object && Map(chapter) is { } mapped)
                parsed.Add(mapped);
        }

        var ordered = parsed.OrderBy(c => c.Start).ToList();
        if (ordered.Count > MaxChapters)
        {
            dropped = ordered.Count - MaxChapters;
            ordered.RemoveRange(MaxChapters, dropped);
        }
        return ordered.Select((c, index) => new ProbedChapter(index, c.Start, c.End, c.Title)).ToList();
    }

    private static (long Start, long End, string? Title)? Map(JsonElement chapter)
    {
        var timeBase = TimeBase(chapter);
        var start = timeBase is { } tb ? IntegerTicks(chapter, "start", tb) : DecimalTicks(chapter, "start_time");
        if (start is not { } startTicks || startTicks < 0 || startTicks >= MaxTicks)
            return null;

        var end = timeBase is { } tbEnd ? IntegerTicks(chapter, "end", tbEnd) : DecimalTicks(chapter, "end_time");
        var endTicks = end is { } e && e > startTicks ? e : startTicks;
        return (startTicks, endTicks, Title(chapter));
    }

    private static (int Num, int Den)? TimeBase(JsonElement chapter)
    {
        if (!chapter.TryGetProperty("time_base", out var value) || value.ValueKind != JsonValueKind.String)
            return null;
        var text = value.GetString()!;
        var slash = text.IndexOf('/', StringComparison.Ordinal);
        if (slash < 0)
            return null;
        return int.TryParse(text.AsSpan(0, slash), NumberStyles.None, CultureInfo.InvariantCulture, out var num)
            && int.TryParse(text.AsSpan(slash + 1), NumberStyles.None, CultureInfo.InvariantCulture, out var den)
            && num > 0 && den > 0
            ? (num, den)
            : null;
    }

    /// <summary>Ticks clamped to <c>MaxTicks</c>, any negative value as <c>-1</c>, so the caps need no overflow checks.</summary>
    private static long? IntegerTicks(JsonElement chapter, string name, (int Num, int Den) timeBase)
    {
        if (!chapter.TryGetProperty(name, out var value))
            return null;
        long raw;
        if (value.ValueKind == JsonValueKind.Number && value.TryGetInt64(out var number))
            raw = number;
        else if (value.ValueKind == JsonValueKind.String
                 && long.TryParse(value.GetString(), NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var parsed))
            raw = parsed;
        else
            return null;
        if (raw < 0)
            return -1;
        var ticks = (Int128)raw * timeBase.Num * TicksPerSecond / timeBase.Den;
        return ticks >= MaxTicks ? MaxTicks : (long)ticks;
    }

    private static long? DecimalTicks(JsonElement chapter, string name)
    {
        if (!chapter.TryGetProperty(name, out var value))
            return null;
        decimal seconds;
        if (value.ValueKind == JsonValueKind.Number && value.TryGetDecimal(out var number))
            seconds = number;
        else if (value.ValueKind == JsonValueKind.String
                 && decimal.TryParse(value.GetString(), NumberStyles.Float, CultureInfo.InvariantCulture, out var parsed))
            seconds = parsed;
        else
            return null;
        if (seconds >= MaxSeconds)
            return MaxTicks;
        if (seconds < 0)
            return -1;
        return (long)decimal.Round(seconds * TicksPerSecond);
    }

    private static string? Title(JsonElement chapter)
    {
        if (!chapter.TryGetProperty("tags", out var tags) || tags.ValueKind != JsonValueKind.Object
            || FfprobeOutput.Tag(tags, "title") is not { } raw)
            return null;
        var cleaned = new StringBuilder(raw.Length);
        foreach (var c in raw)
        {
            if (c >= 0x20 && c != 0x7F)
                cleaned.Append(c);
        }
        var title = cleaned.ToString().Trim();
        return title.Length == 0 ? null : FfprobeOutput.Cut(title, MediaChapter.MaxTitleLength);
    }
}
