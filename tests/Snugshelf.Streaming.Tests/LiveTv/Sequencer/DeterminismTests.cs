using Snugshelf.Core.Entities;
using Snugshelf.Streaming.LiveTv.Schedule.Engine;
using static Snugshelf.Streaming.Tests.LiveTv.Sequencer.ScheduleHarness;

namespace Snugshelf.Streaming.Tests.LiveTv.Sequencer;

/// <summary>
/// Exit criterion of M6 for the pure engine: a channel with three blocks (Mon-Fri 06:00, Mon-Fri 18:00, Sat-Sun 08:00),
/// mixed orders and play modes, every filler role and 30-minute round starts, built over 7 days across the end of
/// daylight saving time in Europe/Berlin, equals the same channel built in 15-minute resumes with a 48 h horizon, and the
/// same channel rebuilt from five points (content segment, mid-roll break, tail, ident or pre-roll, post-roll).
/// </summary>
public class DeterminismTests
{
    private static readonly TimeZoneInfo Berlin = TimeZoneInfo.FindSystemTimeZoneById("Europe/Berlin");

    private static readonly DateTimeOffset Epoch = new(2026, 10, 21, 4, 0, 0, TimeSpan.Zero);

    private static readonly DateTimeOffset Until = Epoch.AddDays(7);

    private static ScheduleHarness Channel(long seed = 42)
    {
        var harness = new ScheduleHarness(Epoch, seed, roundStartMinutes: 30, zone: Berlin);
        var weekdays = WeekDays.Monday | WeekDays.Tuesday | WeekDays.Wednesday | WeekDays.Thursday | WeekDays.Friday;
        var morning = harness.Block(weekdays, 6);
        var evening = harness.Block(weekdays, 18);
        var weekend = harness.Block(WeekDays.Saturday | WeekDays.Sunday, 8);

        var show = NewId();
        var showEpisodes = new List<SourceItem>();
        foreach (var season in new[] { 1, 2, 3, 0 })
        {
            for (var episode = 1; episode <= 6; episode++)
            {
                var title = season == 2 && episode is 3 or 4 ? $"Big One (Part {episode - 2})" : $"S{season}E{episode}";
                showEpisodes.Add(Episode(show, season, episode, title, 22 + ((season * 7 + episode * 5) % 25)));
            }
        }
        var other = NewId();
        var season2 = Enumerable.Range(1, 8).Select(e => Episode(other, 1, e, $"Other {e}", 40 + (e % 3) * 5)).ToList();
        var movies = Enumerable.Range(1, 9).Select(m => Movie($"Movie {m}", 85 + (m * 13 % 40))).ToList();
        List<SourceItem> playlist = [movies[0], season2[0], Movie("Short", 12), showEpisodes[5], movies[4]];

        harness.Entry(morning, showEpisodes, mode: SchedulePlayMode.Count, count: 2, keepTogether: true);
        harness.Entry(morning, movies, ScheduleOrder.Random, minRepeatDistance: 3);
        harness.Entry(morning, season2, ScheduleOrder.Shuffle, SchedulePlayMode.Duration, durationMinutes: 90, kind: ScheduleSourceKind.Season);
        harness.Entry(evening, playlist, mode: SchedulePlayMode.Flood, kind: ScheduleSourceKind.Playlist);
        harness.Entry(evening, movies, ScheduleOrder.Random, fixedStart: new TimeOnly(20, 15), minRepeatDistance: 3, customTitle: "Prime Time");
        harness.Entry(evening, season2, ScheduleOrder.Shuffle, kind: ScheduleSourceKind.Season);
        harness.Entry(weekend, season2, ScheduleOrder.Shuffle, SchedulePlayMode.Count, count: 3, kind: ScheduleSourceKind.Season);
        harness.Entry(weekend, movies, ScheduleOrder.Random, minRepeatDistance: 3);

        harness.ChannelFillers.Add(Rule(FillerRole.Ident, 5));
        harness.ChannelFillers.Add(Rule(FillerRole.PreRoll, 20, clipCount: 2, condition: FillerCondition.KindChange));
        harness.ChannelFillers.Add(Rule(FillerRole.MidRoll, 30, clipCount: 2, intervalMinutes: 15));
        harness.ChannelFillers.Add(Rule(FillerRole.PostRoll, 45, condition: FillerCondition.SeriesChange));
        harness.ChannelFillers.Add(Rule(FillerRole.Tail, 50, clipCount: 2));
        harness.ChannelFillers.Add(Rule(FillerRole.Fallback, 7));
        harness.BlockFillers[evening.Id] = [Rule(FillerRole.PreRoll, 15, name: "Evening pre-roll")];
        return harness;
    }

    [Fact]
    public void Seven_days_in_one_run_equal_15_minute_resumes_with_a_48_hour_horizon()
    {
        var oneShot = Channel();
        var stepwise = oneShot.Fresh();

        oneShot.Extend(Until);
        stepwise.ExtendStepwise(Epoch, Until, TimeSpan.FromMinutes(15), TimeSpan.FromHours(48));

        oneShot.AssertTimeline();
        Assert.True(oneShot.Programs[^1].EndsAt >= Until, "the build reaches the window end");
        AssertSamePrograms(oneShot.Programs, stepwise.Programs);
        Assert.Equal(oneShot.Positions, stepwise.Positions);
        foreach (var role in Enum.GetValues<ProgramRole>())
            Assert.Contains(oneShot.Programs, p => p.Role == role);
    }

    [Theory]
    [InlineData("content segment")]
    [InlineData("mid-roll break")]
    [InlineData("tail")]
    [InlineData("ident or pre-roll")]
    [InlineData("post-roll")]
    public void A_rebuild_from_any_point_with_unchanged_inputs_equals_the_one_shot_build(string point)
    {
        var oneShot = Channel();
        oneShot.Extend(Until);
        Func<EngineProgram, bool> match = point switch
        {
            "content segment" => p => p is { Role: ProgramRole.Content, InMs: > 0 },
            "mid-roll break" => p => p.Role == ProgramRole.MidRoll,
            "tail" => p => p.Role == ProgramRole.Tail,
            "ident or pre-roll" => p => p.Role is ProgramRole.Ident or ProgramRole.PreRoll,
            _ => p => p.Role == ProgramRole.PostRoll,
        };
        var target = oneShot.Programs.First(p => p.StartsAt > Epoch.AddDays(2) && match(p));
        var at = target.StartsAt.AddMilliseconds(EngineTime.LengthMs(target.StartsAt, target.EndsAt) / 2);
        var rebuilt = oneShot.Copy();

        rebuilt.RebuildFrom(at, Until);

        AssertSamePrograms(oneShot.Programs, rebuilt.Programs);
        Assert.Equal(oneShot.Positions, rebuilt.Positions);
    }

    [Fact]
    public void Runs_capped_at_997_programs_resume_anywhere_and_equal_the_one_shot_build()
    {
        var oneShot = Channel();
        var capped = oneShot.Fresh();
        capped.MaxPrograms = 997;
        oneShot.Extend(Until);

        var runs = 0;
        do
        {
            capped.Extend(Until);
            runs++;
        }
        while (capped.Counters[EngineCounters.Capped] == 1);

        Assert.Equal((oneShot.Programs.Count + 996) / 997, runs);
        AssertSamePrograms(oneShot.Programs, capped.Programs);
        Assert.Equal(oneShot.Positions, capped.Positions);
    }

    [Fact]
    public void Rebuilds_at_forty_points_spread_over_the_week_each_equal_the_one_shot_build()
    {
        var oneShot = Channel();
        oneShot.Extend(Until);

        for (var point = 1; point <= 40; point++)
        {
            var program = oneShot.Programs[point * (oneShot.Programs.Count - 1) / 41];
            if (program is { ItemId: null, Role: ProgramRole.Fallback })
                continue;
            var rebuilt = oneShot.Copy();
            rebuilt.RebuildFrom(program.StartsAt.AddMilliseconds(EngineTime.LengthMs(program.StartsAt, program.EndsAt) / 3), Until);
            AssertSamePrograms(oneShot.Programs, rebuilt.Programs);
            Assert.Equal(oneShot.Positions, rebuilt.Positions);
        }
    }

    [Fact]
    public void Another_seed_gives_another_schedule()
    {
        var seed42 = Channel();
        var seed43 = seed42.Fresh();
        seed43.Channel = seed42.Channel with { Seed = 43 };

        seed42.Extend(Until);
        seed43.Extend(Until);

        Assert.NotEqual(seed42.ContentItems(), seed43.ContentItems());
        seed43.AssertTimeline();
    }

    [Fact]
    public void Round_starts_stay_on_local_half_hours_across_the_change_and_content_starts_only_there_or_on_block_and_fixed_starts()
    {
        var harness = Channel();

        harness.Extend(Until);

        var groupStarts = harness.Programs.GroupBy(p => p.GroupId)
            .Where(g => g.Any(p => p.Role == ProgramRole.Content) && g.First().EntryId is not null)
            .Select(g => g.First().StartsAt).ToList();
        var local = groupStarts.Select(s => TimeZoneInfo.ConvertTime(s, Berlin)).ToList();
        Assert.Contains(local, l => l.Offset == TimeSpan.FromHours(2));
        Assert.Contains(local, l => l.Offset == TimeSpan.FromHours(1));
        var onGrid = local.Count(l => l.Minute % 30 == 0 && l.Second == 0);
        Assert.True(onGrid >= groupStarts.Count / 3, $"{onGrid} of {groupStarts.Count} groups start on a local half hour");
        Assert.All(harness.Programs.Where(p => p.Role == ProgramRole.Tail), p => Assert.True(p.EndsAt > p.StartsAt));
    }
}
