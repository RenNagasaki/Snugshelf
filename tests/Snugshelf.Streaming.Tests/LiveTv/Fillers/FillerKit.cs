using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using Snugshelf.Core.Entities;
using Snugshelf.Core.Items.Kinds;
using Snugshelf.Streaming.LiveTv.Schedule.Engine;
using Snugshelf.Streaming.LiveTv.Schedule.Engine.Fillers;

namespace Snugshelf.Streaming.Tests.LiveTv.Fillers;

/// <summary>Items, clips, rules and a readable program format for the filler planner tests (UTC times, Berlin zone).</summary>
public sealed class FillerKit
{
    public static readonly TimeZoneInfo Berlin = TimeZoneInfo.FindSystemTimeZoneById("Europe/Berlin");

    /// <summary>2026-06-01 08:00 UTC = 10:00 local in Berlin (summer time).</summary>
    public static readonly DateTimeOffset Ten = new(2026, 6, 1, 8, 0, 0, TimeSpan.Zero);

    private readonly Dictionary<Guid, string> _names = [];

    public FillerPlanner Planner { get; } = new(new ScheduleCalendar());

    public static long Min(double minutes) => (long)(minutes * 60_000);

    public static long Sec(double seconds) => (long)(seconds * 1000);

    public static DateTimeOffset At(int hour, int minute, int second = 0) =>
        new(2026, 6, 1, hour, minute, second, TimeSpan.Zero);

    public SourceItem Clip(string name, long ms) => Item(name, TestKinds.Clip, ItemKindRole.Standalone, ms);

    public SourceItem Movie(string name, long ms, params long[] chapters) => Item(name, TestKinds.Movie, ItemKindRole.Standalone, ms, chapters: chapters);

    public SourceItem Episode(string name, string show, int season, int episode, long ms, params long[] chapters) =>
        Item(name, TestKinds.Episode, ItemKindRole.SeriesEntry, ms, show, season, episode, chapters);

    public static FillerRule Rule(
        FillerRole role,
        IReadOnlyList<SourceItem> clips,
        FillerCondition condition = FillerCondition.Always,
        int clipCount = 1,
        FillerOrder order = FillerOrder.Chronological,
        MidRollMode? mode = null,
        int? interval = null,
        int spacing = 8,
        Guid? presetId = null) =>
        new(role, presetId ?? Id($"preset-{role}"), condition, mode, interval, spacing, clipCount, order, clips);

    public static EngineChannel Channel(int? roundStartMinutes = null, long seed = 42) =>
        new(seed, Berlin, roundStartMinutes, Ten);

    public static GroupContext Context(
        IReadOnlyList<FillerRule> rules,
        long groupId = 0,
        DateTimeOffset? start = null,
        bool atBlockStart = false,
        bool atRoundStart = false,
        SourceItem? previous = null,
        IReadOnlyList<EngineProgram>? kept = null,
        int? roundStartMinutes = null,
        long seed = 42) =>
        new(Channel(roundStartMinutes, seed), new FillerSet(rules), groupId, start ?? Ten, atBlockStart, atRoundStart,
            previous, kept ?? []);

    /// <summary>"Role name HH:mm:ss-HH:mm:ss in-out" with in/out in seconds; item-less programs show "-" and must have an empty title.</summary>
    public string Show(EngineProgram p)
    {
        if (p.ItemId is null)
            Assert.Equal(string.Empty, p.Title);
        var name = p.ItemId is { } id ? _names[id] : "-";
        return string.Create(CultureInfo.InvariantCulture,
            $"{p.Role} {name} {p.StartsAt:HH:mm:ss}-{p.EndsAt:HH:mm:ss} {p.InMs / 1000.0}-{p.OutMs / 1000.0}");
    }

    public string[] Show(IEnumerable<EngineProgram> programs) => [.. programs.Select(Show)];

    public static Guid Id(string name) => new(MD5.HashData(Encoding.UTF8.GetBytes(name)));

    private SourceItem Item(string name, ItemKind kind, ItemKindRole role, long ms, string? show = null, int? season = null, int? episode = null,
        IReadOnlyList<long>? chapters = null)
    {
        var id = Id(name);
        _names[id] = name;
        return new SourceItem(id, Id($"version-{name}"), kind, role, show is null ? null : Id($"show-{show}"), season, episode, name,
            show, ms, Ten.AddDays(-30), chapters ?? []);
    }
}
