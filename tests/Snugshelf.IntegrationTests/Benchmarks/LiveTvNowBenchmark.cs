using System.Diagnostics;
using System.Globalization;
using System.Net;
using Microsoft.Extensions.DependencyInjection;
using Snugshelf.Core.Data;
using Snugshelf.Core.Entities;
using Snugshelf.Core.Libraries;
using Snugshelf.IntegrationTests.Database;
using Snugshelf.IntegrationTests.LiveTv.Schedule;
using Snugshelf.IntegrationTests.Postgres;
using Snugshelf.LibraryTypes.Video;
using Snugshelf.Server.Http;

namespace Snugshelf.IntegrationTests.Benchmarks;

/// <summary>
/// Live TV <c>now</c> (plan <c>m6-schedule</c>, acceptance "<c>now</c>"): 20 channels with 48 h materialized by the real
/// builder (show, random movies, every filler role, round starts), then 2,000 <c>GET /channels/{id}/now</c> calls through
/// HTTP across channels and points in the window; reports p50, p95 (target below 50 ms) and the maximum.
/// </summary>
[Trait(Bench.Category, Bench.Name)]
public sealed class LiveTvNowBenchmark(PostgresFixture postgres)
{
    private const int Channels = 20;
    private const int Calls = 2_000;
    private const int Warmup = 40;

    /// <summary>Monday 2026-12-07 00:00 UTC.</summary>
    private static readonly DateTimeOffset T = new(2026, 12, 7, 0, 0, 0, TimeSpan.Zero);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Now_over_20_channels_with_48_hours_materialized(DatabaseKind kind)
    {
        Bench.SkipUnlessEnabled();
        await using var rig = await ScheduleRig.StartAsync(kind, postgres, T, s => s.Configure<RateLimitOptions>(o => o.Api.PermitLimit = 100_000));
        rig.HorizonHours = 48;
        var channelIds = await SeedAsync(rig);

        var build = Stopwatch.StartNew();
        long programs = 0;
        foreach (var channelId in channelIds)
            programs += (await rig.RunAsync(channelId)).Programs;
        build.Stop();

        var times = new List<double>(Calls);
        for (var i = 0; i < Warmup + Calls; i++)
        {
            var channelId = channelIds[i % Channels];
            var at = T.AddMinutes((i * 37) % (47 * 60));
            var url = $"/channels/{channelId}/now?at={Uri.EscapeDataString(at.ToString("O", CultureInfo.InvariantCulture))}";
            var watch = Stopwatch.StartNew();
            using var response = await rig.Host.SendAsync(HttpMethod.Get, url);
            await response.Content.ReadAsByteArrayAsync(Ct);
            watch.Stop();
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            if (i >= Warmup)
                times.Add(watch.Elapsed.TotalMilliseconds);
        }

        await Bench.ReportAsync($"LiveTvNow {kind}: {Channels} channels, {programs} programs over 48 h (built in {Bench.S(build.Elapsed)}), "
            + $"{Calls} now calls: p50 {Bench.Ms(Bench.Percentile(times, 50))}, p95 {Bench.Ms(Bench.Percentile(times, 95))}, "
            + $"max {Bench.Ms(times.Max())} (target p95 < 50 ms)");
    }

    private static async Task<List<Guid>> SeedAsync(ScheduleRig rig)
    {
        var scene = new ScheduleScene();
        var shows = scene.Library(VideoTypeNames.Shows);
        var movies = scene.Library(VideoTypeNames.Movies);
        var clips = scene.Library(VideoTypeNames.Clips);
        var show = scene.Show(shows, "Daily");
        for (var s = 1; s <= 2; s++)
        {
            var season = scene.Season(shows, show, s);
            for (var e = 1; e <= 12; e++)
                scene.Episode(shows, season, e, 22 + ((e * 7) % 23), chapterMinutes: [0, 9, 17]);
        }
        var features = scene.Playlist(rig.AdminId, [.. Enumerable.Range(1, 10).Select(i => scene.Movie(movies, $"Feature {i}", 85 + (i * 4), null, 0, 30, 60))]);
        for (var i = 1; i <= 20; i++)
            scene.Clip(clips, $"Ad {i}", 15_000 + (i * 750), null, "ads");
        for (var i = 1; i <= 6; i++)
            scene.Clip(clips, $"Tail {i}", 60_000 + (i * 10_000), null, "tail");

        var ids = new List<Guid>();
        for (var c = 0; c < Channels; c++)
        {
            var channel = scene.Channel(rig.AdminId, T, "Europe/Berlin", 30, seed: 1_000 + c);
            var days = scene.Block(channel, ScheduleScene.Weekdays, 6);
            scene.Entry(days, ScheduleSourceKind.Show, show.Id, mode: SchedulePlayMode.Count, count: 2);
            var evenings = scene.Block(channel, ScheduleScene.Weekdays, 18);
            scene.Entry(evenings, ScheduleSourceKind.Playlist, features.Id, ScheduleOrder.Random, minRepeatDistance: 3);
            var weekends = scene.Block(channel, WeekDays.Saturday | WeekDays.Sunday, 8);
            scene.Entry(weekends, ScheduleSourceKind.Show, show.Id, ScheduleOrder.Shuffle, SchedulePlayMode.Flood);
            scene.Filler(channel, scene.Preset(rig.AdminId, FillerRole.PreRoll, "ads", clipCount: 2, order: FillerOrder.Shuffle));
            scene.Filler(channel, scene.Preset(rig.AdminId, FillerRole.MidRoll, "ads", clipCount: 2, order: FillerOrder.Random,
                midRollMode: MidRollMode.Chapters, intervalMinutes: 15));
            scene.Filler(channel, scene.Preset(rig.AdminId, FillerRole.PostRoll, "ads"));
            scene.Filler(channel, scene.Preset(rig.AdminId, FillerRole.Tail, "tail", clipCount: 2));
            ids.Add(channel.Id);
        }
        await rig.SaveAsync(scene);
        return ids;
    }
}
