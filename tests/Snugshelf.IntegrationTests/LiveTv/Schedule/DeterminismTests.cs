using System.Diagnostics;
using Microsoft.EntityFrameworkCore;
using Snugshelf.Core.Data;
using Snugshelf.Core.Entities;
using Snugshelf.Core.Jobs;
using Snugshelf.Core.Libraries;
using Snugshelf.Core.LiveTv;
using Snugshelf.IntegrationTests.Database;
using Snugshelf.IntegrationTests.Postgres;
using Snugshelf.LibraryTypes.Video;
using Snugshelf.Streaming.LiveTv.Schedule;

namespace Snugshelf.IntegrationTests.LiveTv.Schedule;

/// <summary>
/// The exit criterion and the daylight-saving criteria of plan <c>m6-schedule</c> end to end (T7): real rows, the builder
/// through <see cref="IChannelSchedule"/>, one run through the real <c>channel-schedule</c> handler, both providers.
/// </summary>
public sealed class DeterminismTests(PostgresFixture postgres)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    /// <summary>Monday 2026-12-07 00:00 in Europe/Berlin.</summary>
    private static readonly DateTimeOffset T = new(2026, 12, 6, 23, 0, 0, TimeSpan.Zero);

    private const int Week = 168;

    private sealed record ExitScene(Guid ChannelId);

    /// <summary>
    /// Three blocks (Mon-Fri 06:00, Mon-Fri 18:00, Sat-Sun 08:00), a chronological show, a shuffled season, random movies with
    /// <c>MinRepeatDistance</c> 3, a playlist, every filler role and 30-minute round starts, seed 42.
    /// </summary>
    private static async Task<ExitScene> ExitSceneAsync(ScheduleRig rig)
    {
        var scene = new ScheduleScene();
        var shows = scene.Library(VideoTypeNames.Shows);
        var movies = scene.Library(VideoTypeNames.Movies);
        var clips = scene.Library(VideoTypeNames.Clips);

        var alpha = scene.Show(shows, "Alpha");
        var alphaOne = scene.Season(shows, alpha, 1);
        var alphaSpecials = scene.Season(shows, alpha, 0);
        for (var e = 1; e <= 8; e++)
            scene.Episode(shows, alphaOne, e, 21 + (e % 4), chapterMinutes: e % 2 == 0 ? [0, 9.5, 16] : []);
        scene.Episode(shows, alphaSpecials, 1, 24);
        var beta = scene.Show(shows, "Beta");
        var betaOne = scene.Season(shows, beta, 1);
        for (var e = 1; e <= 6; e++)
            scene.Episode(shows, betaOne, e, 40 + e, chapterMinutes: [0, 12, 27]);

        var feature = Enumerable.Range(1, 6)
            .Select(i => scene.Movie(movies, $"Feature {i}", 84 + (i * 5), chapterMinutes: i % 3 == 0 ? [] : [0, 31, 58, 77])).ToArray();
        var shorts = Enumerable.Range(1, 3).Select(i => scene.Movie(movies, $"Short {i}", 48 + (i * 4))).ToArray();
        var randomList = scene.Playlist(rig.AdminId, feature);
        var shortList = scene.Playlist(rig.AdminId, shorts);

        for (var i = 1; i <= 6; i++)
            scene.Clip(clips, $"Ad {i}", 15_000 + (i * 4_000), null, "ads");
        for (var i = 1; i <= 3; i++)
            scene.Clip(clips, $"Promo {i}", 20_000 + (i * 1_000), null, "promo");
        for (var i = 1; i <= 4; i++)
            scene.Clip(clips, $"Tail {i}", 90_000 + (i * 30_000), null, "tail");
        scene.Clip(clips, "Loop", 75_000, null, "loop");
        scene.Clip(clips, "Ident", 5_000, null, "ident");

        var channel = scene.Channel(rig.AdminId, T, "Europe/Berlin", 30);
        var mornings = scene.Block(channel, ScheduleScene.Weekdays, 6);
        var evenings = scene.Block(channel, ScheduleScene.Weekdays, 18);
        var weekends = scene.Block(channel, WeekDays.Saturday | WeekDays.Sunday, 8);
        scene.Entry(mornings, ScheduleSourceKind.Show, alpha.Id, mode: SchedulePlayMode.Count, count: 2);
        scene.Entry(mornings, ScheduleSourceKind.Season, betaOne.Id, ScheduleOrder.Shuffle);
        scene.Entry(evenings, ScheduleSourceKind.Playlist, randomList.Id, ScheduleOrder.Random, minRepeatDistance: 3);
        scene.Entry(evenings, ScheduleSourceKind.Playlist, shortList.Id);
        scene.Entry(weekends, ScheduleSourceKind.Show, alpha.Id, mode: SchedulePlayMode.Duration, durationMinutes: 120);
        scene.Entry(weekends, ScheduleSourceKind.Playlist, randomList.Id, ScheduleOrder.Random, SchedulePlayMode.Flood, minRepeatDistance: 3,
            customTitle: "Weekend feature");

        scene.Filler(channel, scene.Preset(rig.AdminId, FillerRole.Ident, "ident"));
        scene.Filler(channel, scene.Preset(rig.AdminId, FillerRole.PreRoll, "ads", FillerCondition.SeriesChange, 2, FillerOrder.Shuffle));
        scene.Filler(channel, scene.Preset(rig.AdminId, FillerRole.MidRoll, "ads", clipCount: 2, order: FillerOrder.Random,
            midRollMode: MidRollMode.Chapters, intervalMinutes: 20));
        scene.Filler(channel, scene.Preset(rig.AdminId, FillerRole.PostRoll, "ads"));
        scene.Filler(channel, scene.Preset(rig.AdminId, FillerRole.Tail, "tail", clipCount: 2, order: FillerOrder.Shuffle));
        scene.Filler(channel, scene.Preset(rig.AdminId, FillerRole.Fallback, "loop"));
        scene.Filler(channel, scene.Preset(rig.AdminId, FillerRole.PreRoll, "promo"), evenings);
        await rig.SaveAsync(scene);
        return new ExitScene(channel.Id);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task One_shot_incremental_and_rebuilt_weeks_are_equal_and_another_seed_differs(DatabaseKind kind)
    {
        var watch = Stopwatch.StartNew();
        await using var rig = await ScheduleRig.StartAsync(kind, postgres, T);
        var channelId = (await ExitSceneAsync(rig)).ChannelId;
        var until = T.AddHours(Week);

        rig.HorizonHours = Week;
        var oneShotOutcome = await rig.RunAsync(channelId);
        var oneShot = await rig.RowsAsync(channelId);
        var oneShotPositions = await rig.PositionsAsync(channelId);
        Timeline.AssertContiguous(oneShot, T, until);
        Assert.Equal(oneShot.Count, oneShotOutcome.Programs);
        Assert.False(oneShotOutcome.Capped);
        AssertEveryRoleAndOrderPlays(oneShot);

        var points = RebuildPoints(oneShot);
        foreach (var (what, point) in points)
        {
            rig.Clock.Now = new DateTimeOffset(point.Year, point.Month, point.Day, point.Hour, 0, 0, TimeSpan.Zero);
            rig.HorizonHours = Week - (int)(rig.Clock.Now - T).TotalHours;
            await rig.RunAsync(channelId, ChannelScheduleOperation.RebuildFrom, point);
            Timeline.AssertSame(oneShot, await rig.RowsAsync(channelId), $"rebuild inside {what} at {point:O}");
        }

        await rig.ClearAsync(channelId);
        rig.HorizonHours = 24;
        Job? handlerRun = null;
        for (var now = T; now.AddHours(24) <= until; now = now.AddHours(3))
        {
            rig.Clock.Now = now;
            if (now == T.AddHours(72))
                handlerRun = await rig.RunJobAsync(channelId);
            else
                await rig.RunAsync(channelId);
        }
        Timeline.AssertSame(oneShot, await rig.RowsAsync(channelId), "3-hour steps");
        Assert.Equal(JobState.Succeeded, handlerRun!.State);
        Assert.Equal(0, JobResults.Read(handlerRun.Result)![ChannelScheduleOutcome.VanishedCounter]);
        var incrementalPositions = await rig.PositionsAsync(channelId);
        Assert.Equal(oneShotPositions.Keys.Order(), incrementalPositions.Keys.Order());
        foreach (var (entryId, expected) in oneShotPositions)
        {
            var actual = incrementalPositions[entryId];
            Assert.Equal((expected.Round, expected.Index, expected.RoundSeed, expected.RoundStartedAt),
                (actual.Round, actual.Index, actual.RoundSeed, actual.RoundStartedAt));
        }

        await rig.ClearAsync(channelId);
        await using (var db = await rig.Host.ContextAsync())
            await db.Channels.Where(c => c.Id == channelId).ExecuteUpdateAsync(u => u.SetProperty(c => c.Seed, 43L), Ct);
        rig.Clock.Now = T;
        rig.HorizonHours = Week;
        await rig.RunAsync(channelId);
        var otherSeed = await rig.RowsAsync(channelId);
        Timeline.AssertContiguous(otherSeed, T, until);
        Assert.NotEqual(oneShot, otherSeed);

        TestContext.Current.TestOutputHelper?.WriteLine($"{kind}: {oneShot.Count} programs, {points.Count} rebuilds, 49 runs, seed 43 in {watch.Elapsed.TotalSeconds:F1} s");
    }

    /// <summary>The week exercises what the criterion names, so the equality is not trivially true.</summary>
    private static void AssertEveryRoleAndOrderPlays(IReadOnlyList<ProgramRow> rows)
    {
        foreach (var role in new[] { ProgramRole.Content, ProgramRole.Ident, ProgramRole.PreRoll, ProgramRole.MidRoll, ProgramRole.PostRoll, ProgramRole.Tail })
            Assert.Contains(rows, r => r.Role == role);
        Assert.Contains(rows, r => r.Title.StartsWith("Alpha - S01E", StringComparison.Ordinal));
        Assert.Contains(rows, r => r.Title.StartsWith("Beta - S01E", StringComparison.Ordinal));
        Assert.Contains(rows, r => r.Title.StartsWith("Short ", StringComparison.Ordinal));
        Assert.Contains(rows, r => r.Title.StartsWith("Feature ", StringComparison.Ordinal));
        Assert.Contains(rows, r => r.Title == "Weekend feature");
    }

    /// <summary>
    /// Five rebuild points after the first day, each in the middle of a program: a content segment, a mid-roll break, a tail,
    /// an ident or pre-roll and a post-roll, in time order.
    /// </summary>
    private static List<(string What, DateTimeOffset Point)> RebuildPoints(IReadOnlyList<ProgramRow> rows)
    {
        var points = new List<(string, DateTimeOffset)>();
        var from = T.AddHours(26);
        foreach (var (what, match) in new (string, Func<ProgramRow, bool>)[]
        {
            ("a content segment", r => r is { Role: ProgramRole.Content, ItemId: not null } && r.InTicks > 0),
            ("a mid-roll break", r => r.Role == ProgramRole.MidRoll),
            ("a tail", r => r.Role == ProgramRole.Tail),
            ("an ident or pre-roll", r => r.Role is ProgramRole.Ident or ProgramRole.PreRoll),
            ("a post-roll", r => r.Role == ProgramRole.PostRoll),
        })
        {
            var program = rows.First(r => r.StartsAt >= from && match(r));
            var point = program.StartsAt.AddMilliseconds(Math.Max(1, (long)(program.EndsAt - program.StartsAt).TotalMilliseconds / 2));
            points.Add((what, point));
            from = point.AddHours(7);
        }
        return points;
    }

    private sealed record DstCase(string Name, string Zone, DateTimeOffset MondayStart, int RoundStartMinutes);

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Daylight_saving_weeks_place_blocks_fixed_starts_and_round_starts_on_exact_instants(DatabaseKind kind)
    {
        await using var rig = await ScheduleRig.StartAsync(kind, postgres, new DateTimeOffset(2026, 3, 2, 5, 0, 0, TimeSpan.Zero));
        rig.HorizonHours = Week;

        // New York, spring (2026-03-08 02:00 EST -> 03:00 EDT): a block at 02:30 starts at 03:00 EDT = 07:00Z.
        var nySpring = await BuildAsync(rig, "America/New_York", Utc(2026, 3, 2, 5), 30, (scene, channel, lib) =>
            scene.Entry(scene.Block(channel, WeekDays.Sunday, 2, 30), ScheduleSourceKind.Movie, scene.Movie(lib, "Gap", 20).Id));
        Assert.Equal(
            [(Utc(2026, 3, 8, 5), "Night"), (Utc(2026, 3, 8, 5, 30), "Night"), (Utc(2026, 3, 8, 6), "Night"), (Utc(2026, 3, 8, 6, 30), "Night"),
                (Utc(2026, 3, 8, 7), "Gap"), (Utc(2026, 3, 8, 7, 30), "Gap")],
            Slice(nySpring, Utc(2026, 3, 8, 5), Utc(2026, 3, 8, 8)));

        // Berlin, spring (2026-03-29 02:00 CET -> 03:00 CEST): 02:30 starts at 01:00Z; next to a 03:00 block only 03:00 starts.
        var berlinGap = await BuildAsync(rig, "Europe/Berlin", Utc(2026, 3, 22, 23), 30, (scene, channel, lib) =>
            scene.Entry(scene.Block(channel, WeekDays.Sunday, 2, 30), ScheduleSourceKind.Movie, scene.Movie(lib, "Gap", 20).Id));
        Assert.Equal(
            [(Utc(2026, 3, 29, 0), "Night"), (Utc(2026, 3, 29, 0, 30), "Night"), (Utc(2026, 3, 29, 1), "Gap"), (Utc(2026, 3, 29, 1, 30), "Gap")],
            Slice(berlinGap, Utc(2026, 3, 29, 0), Utc(2026, 3, 29, 2)));
        var berlinCollision = await BuildAsync(rig, "Europe/Berlin", Utc(2026, 3, 22, 23), 30, (scene, channel, lib) =>
        {
            scene.Entry(scene.Block(channel, WeekDays.Sunday, 2, 30), ScheduleSourceKind.Movie, scene.Movie(lib, "Gap", 20).Id);
            scene.Entry(scene.Block(channel, WeekDays.Sunday, 3), ScheduleSourceKind.Movie, scene.Movie(lib, "Three", 20).Id);
        });
        Assert.Equal(
            [(Utc(2026, 3, 29, 0), "Night"), (Utc(2026, 3, 29, 0, 30), "Night"), (Utc(2026, 3, 29, 1), "Three"), (Utc(2026, 3, 29, 1, 30), "Three")],
            Slice(berlinCollision, Utc(2026, 3, 29, 0), Utc(2026, 3, 29, 2)));
        Assert.DoesNotContain(berlinCollision, r => r.Title == "Gap");

        // Berlin, autumn (2026-10-25 03:00 CEST -> 02:00 CET): a block at 02:30 starts once, in the first pass (00:30Z), and
        // its three entries continue through the second pass; round starts in both passes.
        var berlinRepeat = await BuildAsync(rig, "Europe/Berlin", Utc(2026, 10, 18, 22), 30, (scene, channel, lib) =>
        {
            var repeat = scene.Block(channel, WeekDays.Sunday, 2, 30);
            foreach (var title in new[] { "R0", "R1", "R2" })
                scene.Entry(repeat, ScheduleSourceKind.Movie, scene.Movie(lib, title, 20).Id);
        });
        Assert.Equal(
            [(Utc(2026, 10, 24, 23, 30), "Night"), (Utc(2026, 10, 25, 0), "Night"), (Utc(2026, 10, 25, 0, 30), "R0"), (Utc(2026, 10, 25, 1), "R1"),
                (Utc(2026, 10, 25, 1, 30), "R2"), (Utc(2026, 10, 25, 2), "R0")],
            Slice(berlinRepeat, Utc(2026, 10, 24, 23, 30), Utc(2026, 10, 25, 2, 30)));

        // New York, autumn (2026-11-01 02:00 EDT -> 01:00 EST): a fixed start at 01:30 plays once, in the first pass (05:30Z).
        var nyFixed = await BuildAsync(rig, "America/New_York", Utc(2026, 10, 26, 4), 30, (scene, channel, lib) => { }, (scene, night, lib) =>
        {
            scene.Entry(night, ScheduleSourceKind.Movie, scene.Movie(lib, "Flood", 20).Id, mode: SchedulePlayMode.Flood);
            scene.Entry(night, ScheduleSourceKind.Movie, scene.Movie(lib, "Fixed", 20).Id, fixedStart: new TimeOnly(1, 30));
        });
        Assert.Equal(
            [(Utc(2026, 11, 1, 4), "Flood"), (Utc(2026, 11, 1, 4, 30), "Flood"), (Utc(2026, 11, 1, 5), "Flood"), (Utc(2026, 11, 1, 5, 30), "Fixed"),
                (Utc(2026, 11, 1, 6), "Flood"), (Utc(2026, 11, 1, 6, 30), "Flood"), (Utc(2026, 11, 1, 7), "Flood")],
            Slice(nyFixed, Utc(2026, 11, 1, 4), Utc(2026, 11, 1, 7, 30)));

        // Kolkata (+05:30, no DST) with 60-minute round starts: local full hours are UTC half hours.
        var kolkata = await BuildAsync(rig, "Asia/Kolkata", Utc(2026, 11, 1, 18, 30), 60, (scene, channel, lib) =>
            scene.Entry(scene.Block(channel, ScheduleScene.EveryDay, 6), ScheduleSourceKind.Movie, scene.Movie(lib, "Morning", 20).Id));
        Assert.Equal(
            [(Utc(2026, 11, 2, 22, 30), "Base"), (Utc(2026, 11, 2, 23, 30), "Base"), (Utc(2026, 11, 3, 0, 30), "Morning"),
                (Utc(2026, 11, 3, 1, 30), "Morning")],
            Slice(kolkata, Utc(2026, 11, 2, 22), Utc(2026, 11, 3, 2)));
    }

    /// <summary>
    /// A channel on <paramref name="zone"/> created at <paramref name="mondayStart"/> (local Monday 00:00) and built for a week:
    /// block "Base" Mon-Sat 00:00 (Kolkata: every day), block "Night" Sun 00:00 (not in Kolkata), 20-minute movies, no
    /// fillers, so content starts exactly at round starts and item-less fallback fills the rest.
    /// </summary>
    private static async Task<List<ProgramRow>> BuildAsync(ScheduleRig rig, string zone, DateTimeOffset mondayStart, int roundStartMinutes,
        Action<ScheduleScene, Channel, Library> blocks, Action<ScheduleScene, ScheduleBlock, Library>? night = null)
    {
        rig.Clock.Now = mondayStart;
        var scene = new ScheduleScene();
        var movies = scene.Library(VideoTypeNames.Movies);
        var channel = scene.Channel(rig.AdminId, mondayStart, zone, roundStartMinutes);
        var kolkata = zone == "Asia/Kolkata";
        scene.Entry(scene.Block(channel, kolkata ? ScheduleScene.EveryDay : ScheduleScene.MondayToSaturday, 0), ScheduleSourceKind.Movie,
            scene.Movie(movies, "Base", 20).Id);
        if (!kolkata)
        {
            var nightBlock = scene.Block(channel, WeekDays.Sunday, 0);
            if (night is null)
                scene.Entry(nightBlock, ScheduleSourceKind.Movie, scene.Movie(movies, "Night", 20).Id);
            else
                night(scene, nightBlock, movies);
        }
        blocks(scene, channel, movies);
        await rig.SaveAsync(scene);

        var outcome = await rig.RunAsync(channel.Id);
        var rows = await rig.RowsAsync(channel.Id);
        Timeline.AssertContiguous(rows, mondayStart, mondayStart.AddHours(Week));
        Assert.Equal(rows.Count, outcome.Programs);
        Assert.All(rows.Where(r => r.ItemId is null), r => Assert.True(r.EndsAt - r.StartsAt <= TimeSpan.FromMinutes(roundStartMinutes)));
        return rows;
    }

    private static List<(DateTimeOffset, string)> Slice(IEnumerable<ProgramRow> rows, DateTimeOffset from, DateTimeOffset to) =>
        [.. Timeline.ContentStarts(rows).Where(r => r.StartsAt >= from && r.StartsAt < to).Select(r => (r.StartsAt, r.Title))];

    private static DateTimeOffset Utc(int year, int month, int day, int hour, int minute = 0) => new(year, month, day, hour, minute, 0, TimeSpan.Zero);
}
