using System.Diagnostics;
using Microsoft.EntityFrameworkCore;
using Snugshelf.Core.Data;
using Snugshelf.Core.Entities;
using Snugshelf.Core.Libraries;
using Snugshelf.IntegrationTests.Database;
using Snugshelf.IntegrationTests.LiveTv.Schedule;
using Snugshelf.IntegrationTests.Postgres;
using Snugshelf.LibraryTypes.Video;

namespace Snugshelf.IntegrationTests.Benchmarks;

/// <summary>
/// One <c>channel-schedule</c> <c>Extend</c> (plan <c>m6-schedule</c>, acceptance "<c>now</c>", budget below 2 s): a channel
/// with a 500-episode show and 3 presets over 200 clips, 15 streams per file so the default version and the playable check
/// load realistic rows. Reports the first build of the 48-hour window and a follow-up run an hour later.
/// </summary>
[Trait(Bench.Category, Bench.Name)]
public sealed class LiveTvBuildBenchmark(PostgresFixture postgres)
{
    private const int Seasons = 10;
    private const int EpisodesPerSeason = 50;
    private const int ClipCount = 200;
    private const int StreamsPerFile = 15;

    /// <summary>Monday 2026-12-07 00:00 UTC.</summary>
    private static readonly DateTimeOffset T = new(2026, 12, 7, 0, 0, 0, TimeSpan.Zero);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task One_extend_for_a_500_episode_show_and_200_clips(DatabaseKind kind)
    {
        Bench.SkipUnlessEnabled();
        await using var rig = await ScheduleRig.StartAsync(kind, postgres, T);
        rig.HorizonHours = 48;
        var channelId = await SeedAsync(rig);

        var first = Stopwatch.StartNew();
        var built = await rig.RunAsync(channelId);
        first.Stop();
        rig.Clock.Now = T.AddHours(1);
        var next = Stopwatch.StartNew();
        var extended = await rig.RunAsync(channelId);
        next.Stop();

        Assert.True(built.Programs > 0);
        await Bench.ReportAsync($"LiveTvBuild {kind}: {Seasons * EpisodesPerSeason} episodes, 3 presets over {ClipCount} clips, {StreamsPerFile} streams per file: "
            + $"first Extend {Bench.Ms(first.Elapsed.TotalMilliseconds)} ({built.Programs} programs), "
            + $"Extend an hour later {Bench.Ms(next.Elapsed.TotalMilliseconds)} ({extended.Programs} programs) (budget < 2000 ms)");
    }

    private static async Task<Guid> SeedAsync(ScheduleRig rig)
    {
        var scene = new ScheduleScene();
        var shows = scene.Library(VideoTypeNames.Shows);
        var clips = scene.Library(VideoTypeNames.Clips);
        var show = scene.Show(shows, "Long runner");
        for (var s = 1; s <= Seasons; s++)
        {
            var season = scene.Season(shows, show, s);
            for (var e = 1; e <= EpisodesPerSeason; e++)
                scene.Episode(shows, season, e, 20 + ((s + e) % 25), chapterMinutes: [0, 7, 14]);
        }
        for (var i = 1; i <= ClipCount; i++)
            scene.Clip(clips, $"Clip {i:D3}", 10_000 + (i * 300), null, "ads");
        var channel = scene.Channel(rig.AdminId, T, "Europe/Berlin", 30);
        scene.Entry(scene.Block(channel, ScheduleScene.EveryDay, 0), ScheduleSourceKind.Show, show.Id, mode: SchedulePlayMode.Count, count: 3);
        scene.Filler(channel, scene.Preset(rig.AdminId, FillerRole.PreRoll, "ads", clipCount: 2, order: FillerOrder.Shuffle));
        scene.Filler(channel, scene.Preset(rig.AdminId, FillerRole.MidRoll, "ads", clipCount: 2, order: FillerOrder.Random,
            midRollMode: MidRollMode.Chapters, intervalMinutes: 10));
        scene.Filler(channel, scene.Preset(rig.AdminId, FillerRole.Tail, "ads", clipCount: 2));
        await rig.SaveAsync(scene);

        await using var db = await rig.Host.ContextAsync();
        var files = await db.MediaFiles.AsNoTracking().Select(f => f.Id).ToListAsync(Ct);
        foreach (var fileId in files)
        {
            for (var index = 1; index < StreamsPerFile; index++)
            {
                db.MediaStreams.Add(new MediaStream
                {
                    MediaFileId = fileId, Index = index, Type = index <= 6 ? MediaStreamType.Audio : MediaStreamType.Subtitle,
                    Codec = index <= 6 ? "aac" : "subrip", Language = index % 2 == 0 ? "eng" : "deu", Channels = index <= 6 ? 2 : null,
                });
            }
        }
        await db.SaveChangesAsync(Ct);
        return channel.Id;
    }
}
