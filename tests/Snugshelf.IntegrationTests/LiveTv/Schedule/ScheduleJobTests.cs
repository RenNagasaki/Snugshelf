using Microsoft.EntityFrameworkCore;
using Snugshelf.Core.Data;
using Snugshelf.Core.Entities;
using Snugshelf.Core.Events;
using Snugshelf.Core.Items;
using Snugshelf.Core.Jobs;
using Snugshelf.Core.Libraries;
using Snugshelf.Core.LiveTv;
using Snugshelf.IntegrationTests.Database;
using Snugshelf.IntegrationTests.Postgres;
using Snugshelf.LibraryTypes.Video;
using Snugshelf.Streaming.LiveTv.Schedule;
using Snugshelf.Streaming.LiveTv.Schedule.Engine;

namespace Snugshelf.IntegrationTests.LiveTv.Schedule;

/// <summary>
/// The <c>channel-schedule</c> run against the database (plan <c>m6-schedule</c> T7): edits and rebuilds never cut running
/// content, dead air and the program cap, purges, <c>Reset</c>, the owner's view, vanished channels and owners, and the
/// <c>channel</c> events of a run. Both providers.
/// </summary>
public sealed class ScheduleJobTests(PostgresFixture postgres)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    /// <summary>Wednesday 2026-12-02 10:00 UTC.</summary>
    private static readonly DateTimeOffset T = new(2026, 12, 2, 10, 0, 0, TimeSpan.Zero);

    private static DateTimeOffset At(int hour, int minute, int second = 0) => new(2026, 12, 2, hour, minute, second, TimeSpan.Zero);

    private static readonly DayOfWeek[] AllDays = Enum.GetValues<DayOfWeek>();

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Dead_air_then_a_schedule_put_at_10_07_plays_content_at_10_07_or_at_the_next_round_start(DatabaseKind kind)
    {
        await using var rig = await ScheduleRig.StartAsync(kind, postgres, T);
        rig.HorizonHours = 6;
        var scene = new ScheduleScene();
        var movie = scene.Movie(scene.Library(VideoTypeNames.Movies), "Movie", 50);
        var plain = scene.Channel(rig.AdminId, T);
        var rounds = scene.Channel(rig.AdminId, T, roundStartMinutes: 30);
        await rig.SaveAsync(scene);

        await rig.RunAsync(plain.Id);
        await rig.RunAsync(rounds.Id);
        var deadAir = await rig.RowsAsync(plain.Id);
        Assert.Equal(Enumerable.Range(0, 12).Select(i => (T.AddMinutes(30 * i), T.AddMinutes(30 * (i + 1)), (Guid?)null, ProgramRole.Fallback, "")),
            deadAir.Select(r => (r.StartsAt, r.EndsAt, r.ItemId, r.Role, r.Title)));
        Assert.Equal(deadAir.Select(r => (r.StartsAt, r.EndsAt)), (await rig.RowsAsync(rounds.Id)).Select(r => (r.StartsAt, r.EndsAt)));

        rig.Clock.Now = At(10, 7);
        var channels = rig.Service<ILiveTvChannels>();
        foreach (var channel in new[] { plain, rounds })
        {
            var view = (await channels.GetScheduleAsync(rig.Admin, channel.Id, Ct)).Value!;
            var entry = new ScheduleEntryView(null, ScheduleSourceKind.Movie, movie.Id, null, ScheduleOrder.Chronological, SchedulePlayMode.One,
                null, null, null, null, null, false);
            var put = await channels.ReplaceScheduleAsync(rig.Admin, channel.Id,
                view with { Blocks = [new ScheduleBlockView(null, null, AllDays, new TimeOnly(6, 0), [entry], [])] }, Ct);
            Assert.True(put.Succeeded, put.Message);
        }
        Assert.Equal(new[] { plain.Id, rounds.Id }.Select(id => new ChannelScheduleRequest(id, ChannelScheduleOperation.RebuildFrom, At(10, 7))),
            rig.Requests.Requests.Where(r => r.Operation == ChannelScheduleOperation.RebuildFrom));
        rig.Events.Clear();
        await rig.RunAsync(plain.Id, ChannelScheduleOperation.RebuildFrom, At(10, 7));
        await rig.RunAsync(rounds.Id, ChannelScheduleOperation.RebuildFrom, At(10, 7));

        Assert.Equal(
            [(T, At(10, 7), (Guid?)null, ProgramRole.Fallback), (At(10, 7), At(10, 57), movie.Id, ProgramRole.Content)],
            (await rig.RowsAsync(plain.Id)).Take(2).Select(r => (r.StartsAt, r.EndsAt, r.ItemId, r.Role)));
        Assert.Equal(
            [(T, At(10, 7), (Guid?)null, ProgramRole.Fallback), (At(10, 7), At(10, 30), null, ProgramRole.Fallback),
                (At(10, 30), At(11, 20), movie.Id, ProgramRole.Content)],
            (await rig.RowsAsync(rounds.Id)).Take(3).Select(r => (r.StartsAt, r.EndsAt, r.ItemId, r.Role)));
        Assert.Equal([plain.Id, rounds.Id], rig.Events.Where(e => e.Change == ChannelChange.Programs).Select(e => e.ChannelId));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task RebuildFrom_keeps_what_started_until_the_point_and_cuts_only_item_less_fallback(DatabaseKind kind)
    {
        await using var rig = await ScheduleRig.StartAsync(kind, postgres, T);
        rig.HorizonHours = 6;
        var scene = new ScheduleScene();
        var tick = scene.Movie(scene.Library(VideoTypeNames.Movies), "Tick", 3);
        var content = scene.Channel(rig.AdminId, T);
        scene.Entry(scene.Block(content, ScheduleScene.EveryDay, 0), ScheduleSourceKind.Movie, tick.Id);
        var empty = scene.Channel(rig.AdminId, T);
        await rig.SaveAsync(scene);
        await rig.RunAsync(content.Id);
        await rig.RunAsync(empty.Id);
        var before = await rig.ProgramsAsync(content.Id);

        rig.Clock.Now = At(10, 5);
        var rebuilt = await rig.RunAsync(content.Id, ChannelScheduleOperation.RebuildFrom, T);

        var after = await rig.ProgramsAsync(content.Id);
        Assert.Equal(before.Take(2).Select(p => (p.Id, p.StartsAt)), after.Take(2).Select(p => (p.Id, p.StartsAt)));
        Assert.Equal([T, At(10, 3)], after.Take(2).Select(p => p.StartsAt.ToUniversalTime()));
        Assert.DoesNotContain(after.Skip(2), p => before.Any(b => b.Id == p.Id));
        Assert.Equal(before.Count - 2, rebuilt.Dropped);
        Assert.Equal(before.Select(ProgramRow.Of), after.Take(before.Count).Select(ProgramRow.Of));

        rig.Clock.Now = At(10, 30);
        var emptyBefore = await rig.ProgramsAsync(empty.Id);
        var atStart = await rig.RunAsync(empty.Id, ChannelScheduleOperation.RebuildFrom, At(10, 30));
        var emptyAfter = await rig.ProgramsAsync(empty.Id);
        Assert.Equal(emptyBefore.Count - 1, atStart.Dropped);
        Assert.Equal(emptyBefore[0].Id, emptyAfter[0].Id);
        Assert.DoesNotContain(emptyAfter, p => p.Id == emptyBefore[1].Id);
        Assert.Equal((At(10, 30), At(11, 0), (Guid?)null), (emptyAfter[1].StartsAt.ToUniversalTime(), emptyAfter[1].EndsAt.ToUniversalTime(), emptyAfter[1].ItemId));

        rig.Clock.Now = At(10, 40);
        await rig.RunAsync(empty.Id, ChannelScheduleOperation.RebuildFrom, At(10, 40));
        var cut = await rig.ProgramsAsync(empty.Id);
        Assert.Equal((emptyAfter[1].Id, At(10, 30), At(10, 40)), (cut[1].Id, cut[1].StartsAt.ToUniversalTime(), cut[1].EndsAt.ToUniversalTime()));
        Assert.Equal((At(10, 40), At(11, 0), ProgramRole.Fallback), (cut[2].StartsAt.ToUniversalTime(), cut[2].EndsAt.ToUniversalTime(), cut[2].Role));
        Timeline.AssertContiguous([.. cut.Select(ProgramRow.Of)], T, At(16, 40));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task RebuildFrom_inside_a_group_keeps_the_running_program_and_continues_the_group_with_its_group_id(DatabaseKind kind)
    {
        await using var rig = await ScheduleRig.StartAsync(kind, postgres, T);
        rig.HorizonHours = 6;
        var scene = new ScheduleScene();
        var movie = scene.Movie(scene.Library(VideoTypeNames.Movies), "Chaptered", 60, null, 0, 20, 40);
        var clips = scene.Library(VideoTypeNames.Clips);
        for (var i = 1; i <= 5; i++)
            scene.Clip(clips, $"Ad {i}", 10_000 * i, null, "ads");
        var channel = scene.Channel(rig.AdminId, T, roundStartMinutes: 30);
        scene.Entry(scene.Block(channel, ScheduleScene.EveryDay, 0), ScheduleSourceKind.Movie, movie.Id);
        scene.Filler(channel, scene.Preset(rig.AdminId, FillerRole.PreRoll, "ads", order: FillerOrder.Random));
        scene.Filler(channel, scene.Preset(rig.AdminId, FillerRole.MidRoll, "ads", clipCount: 2, order: FillerOrder.Random,
            midRollMode: MidRollMode.Chapters, intervalMinutes: 20));
        scene.Filler(channel, scene.Preset(rig.AdminId, FillerRole.PostRoll, "ads", order: FillerOrder.Shuffle));
        await rig.SaveAsync(scene);
        await rig.RunAsync(channel.Id);
        var before = await rig.ProgramsAsync(channel.Id);
        var second = before.Where(p => p.Role == ProgramRole.Content).Skip(1).First();
        var point = second.StartsAt.ToUniversalTime().AddMinutes(5);

        rig.Clock.Now = point;
        var outcome = await rig.RunAsync(channel.Id, ChannelScheduleOperation.RebuildFrom, point);

        var after = await rig.ProgramsAsync(channel.Id);
        Assert.True(outcome.Dropped > 0);
        Assert.Contains(after, p => p.Id == second.Id);
        Assert.Equal(before.Where(p => p.GroupId == second.GroupId).Select(ProgramRow.Of), after.Where(p => p.GroupId == second.GroupId).Select(ProgramRow.Of));
        Assert.Equal([ProgramRole.PreRoll, ProgramRole.Content, ProgramRole.MidRoll, ProgramRole.MidRoll, ProgramRole.Content, ProgramRole.MidRoll,
            ProgramRole.MidRoll, ProgramRole.Content, ProgramRole.PostRoll], after.Where(p => p.GroupId == second.GroupId).Select(p => p.Role).Take(9));
        Assert.Equal(before.Select(ProgramRow.Of), after.Take(before.Count).Select(ProgramRow.Of));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task A_put_deleting_the_running_entry_finishes_its_group_with_channel_wide_fillers_and_starts_entry_0(DatabaseKind kind)
    {
        await using var rig = await ScheduleRig.StartAsync(kind, postgres, T);
        rig.HorizonHours = 6;
        var scene = new ScheduleScene();
        var movies = scene.Library(VideoTypeNames.Movies);
        var a = scene.Movie(movies, "A", 50);
        var b = scene.Movie(movies, "B", 50);
        var clips = scene.Library(VideoTypeNames.Clips);
        var wide = scene.Clip(clips, "Wide", 30_000, null, "wide");
        var blockClip = scene.Clip(clips, "Block", 30_000, null, "block");
        var channel = scene.Channel(rig.AdminId, T);
        var block = scene.Block(channel, ScheduleScene.EveryDay, 0);
        scene.Entry(block, ScheduleSourceKind.Movie, a.Id);
        scene.Entry(block, ScheduleSourceKind.Movie, b.Id);
        scene.Filler(channel, scene.Preset(rig.AdminId, FillerRole.PostRoll, "wide"));
        scene.Filler(channel, scene.Preset(rig.AdminId, FillerRole.PostRoll, "block"), block);
        await rig.SaveAsync(scene);
        await rig.RunAsync(channel.Id);
        Assert.Equal([(T, a.Id, ProgramRole.Content), (At(10, 50), blockClip.Id, ProgramRole.PostRoll), (At(10, 50, 30), b.Id, ProgramRole.Content)],
            (await rig.RowsAsync(channel.Id)).Take(3).Select(r => (r.StartsAt, r.ItemId!.Value, r.Role)));

        rig.Clock.Now = At(10, 10);
        var service = rig.Service<ILiveTvChannels>();
        var view = (await service.GetScheduleAsync(rig.Admin, channel.Id, Ct)).Value!;
        var put = await service.ReplaceScheduleAsync(rig.Admin, channel.Id,
            view with { Blocks = [view.Blocks[0] with { Entries = [view.Blocks[0].Entries[1]] }] }, Ct);
        Assert.True(put.Succeeded, put.Message);
        await rig.RunAsync(channel.Id, ChannelScheduleOperation.RebuildFrom, At(10, 10));

        var rows = await rig.RowsAsync(channel.Id);
        Assert.Equal([(T, a.Id, ProgramRole.Content, (Guid?)null), (At(10, 50), wide.Id, ProgramRole.PostRoll, null),
                (At(10, 50, 30), b.Id, ProgramRole.Content, view.Blocks[0].Entries[1].Id)],
            rows.Take(3).Select(r => (r.StartsAt, r.ItemId!.Value, r.Role, r.EntryId)));
        Assert.Equal(rows[0].GroupId, rows[1].GroupId);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Purging_a_later_item_rebuilds_after_the_running_program_and_purging_the_running_item_ends_its_group(DatabaseKind kind)
    {
        await using var rig = await ScheduleRig.StartAsync(kind, postgres, T);
        rig.HorizonHours = 6;
        var scene = new ScheduleScene();
        var movies = scene.Library(VideoTypeNames.Movies);
        var a = scene.Movie(movies, "A", 50);
        var b = scene.Movie(movies, "B", 50);
        var c = scene.Movie(movies, "C", 50);
        var channel = scene.Channel(rig.AdminId, T);
        var block = scene.Block(channel, ScheduleScene.EveryDay, 0);
        foreach (var movie in new[] { a, b, c })
            scene.Entry(block, ScheduleSourceKind.Movie, movie.Id);
        await rig.SaveAsync(scene);
        await rig.RunAsync(channel.Id);
        Assert.Equal([a.Id, b.Id, c.Id, a.Id], Timeline.ContentStarts(await rig.RowsAsync(channel.Id)).Take(4).Select(r => r.ItemId!.Value));

        rig.Clock.Now = At(10, 20);
        await PurgeAndRebuildAsync(rig, channel.Id, b.Id);
        var afterB = Timeline.ContentStarts(await rig.RowsAsync(channel.Id));
        Assert.Equal([(T, a.Id), (At(10, 50), c.Id), (At(11, 40), a.Id)], afterB.Take(3).Select(r => (r.StartsAt, r.ItemId!.Value)));
        Assert.DoesNotContain(afterB, r => r.ItemId == b.Id);

        rig.Clock.Now = At(10, 30);
        await PurgeAndRebuildAsync(rig, channel.Id, a.Id);
        var rows = await rig.RowsAsync(channel.Id);
        Assert.Equal([(T, At(10, 50), (Guid?)null, ProgramRole.Content), (At(10, 50), At(11, 40), c.Id, ProgramRole.Content)],
            rows.Take(2).Select(r => (r.StartsAt, r.EndsAt, r.ItemId, r.Role)));
        Assert.All(rows.Skip(1).Where(r => r.Role == ProgramRole.Content), r => Assert.Equal(c.Id, r.ItemId));
        Timeline.AssertContiguous(rows, T, At(16, 30));
    }

    private static async Task PurgeAndRebuildAsync(ScheduleRig rig, Guid channelId, Guid itemId)
    {
        await using (var db = await rig.Host.ContextAsync())
            await db.Items.Where(i => i.Id == itemId).ExecuteUpdateAsync(u => u.SetProperty(i => i.RemovedAt, rig.Clock.Now), Ct);
        rig.Requests.Requests.Clear();
        var result = await rig.Service<IItemPurger>().PurgeItemAsync(itemId, rig.AdminId, Ct);
        Assert.True(result.Succeeded, result.Refusal?.Code);
        // The rating triggers may record the same request again later; the purge's own one is already there.
        var request = rig.Requests.Requests.First(r => r.ChannelId == channelId && r.Operation == ChannelScheduleOperation.RebuildFrom);
        Assert.Equal(rig.Clock.Now, request.At);
        await rig.RunAsync(channelId, ChannelScheduleOperation.RebuildFrom, request.At);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Reset_starts_the_source_again_after_the_running_program_and_stores_the_new_round_start(DatabaseKind kind)
    {
        await using var rig = await ScheduleRig.StartAsync(kind, postgres, T);
        rig.HorizonHours = 6;
        var scene = new ScheduleScene();
        var shows = scene.Library(VideoTypeNames.Shows);
        var show = scene.Show(shows, "Show");
        var season = scene.Season(shows, show, 1);
        var episodes = Enumerable.Range(1, 3).Select(e => scene.Episode(shows, season, e, 30)).ToArray();
        var channel = scene.Channel(rig.AdminId, T);
        var entry = scene.Entry(scene.Block(channel, ScheduleScene.EveryDay, 0), ScheduleSourceKind.Show, show.Id);
        await rig.SaveAsync(scene);
        await rig.RunAsync(channel.Id);

        rig.Clock.Now = At(10, 40);
        var outcome = await rig.RunAsync(channel.Id, ChannelScheduleOperation.Reset);

        var starts = Timeline.ContentStarts(await rig.RowsAsync(channel.Id));
        var (e1, e2, e3) = (episodes[0].Id, episodes[1].Id, episodes[2].Id);
        Assert.Equal([e1, e2, e1, e2, e3, e1, e2, e3], starts.Take(8).Select(r => r.ItemId!.Value));
        Assert.Equal(At(11, 0), starts[2].StartsAt);
        var roundStarts = starts.Where(r => r.StartsAt >= At(11, 0) && r.ItemId == e1).Select(r => r.StartsAt).ToList();
        var position = (await rig.PositionsAsync(channel.Id))[entry.Id];
        Assert.Equal((roundStarts.Count - 1, roundStarts[^1]), (position.Round, position.RoundStartedAt.ToUniversalTime()));
        Assert.True(outcome.Dropped > 0);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Dead_air_with_a_two_second_fallback_clip_is_capped_at_20000_programs_and_the_follow_up_equals_an_uncapped_build(DatabaseKind kind)
    {
        await using var rig = await ScheduleRig.StartAsync(kind, postgres, T);
        rig.HorizonHours = 12;
        var scene = new ScheduleScene();
        var movies = scene.Library(VideoTypeNames.Movies);
        var clips = scene.Library(VideoTypeNames.Clips);
        var loop = scene.Clip(clips, "Loop", 2_000, null, "loop");
        scene.Clip(clips, "Zero", 0, null, "loop");
        scene.Clip(clips, "Half", 500, null, "loop");
        var channel = scene.Channel(rig.AdminId, T);
        var block = scene.Block(channel, ScheduleScene.EveryDay, 0);
        scene.Entry(block, ScheduleSourceKind.Movie, scene.Movie(movies, "Zero", 0).Id);
        scene.Entry(block, ScheduleSourceKind.Movie, scene.Movie(movies, "Half", 500.0 / 60_000).Id);
        scene.Filler(channel, scene.Preset(rig.AdminId, FillerRole.Fallback, "loop"));
        await rig.SaveAsync(scene);
        var load = await rig.Builder.LoadAsync(channel.Id, ChannelScheduleOperation.Extend, null, Ct);
        var uncapped = rig.Service<ScheduleEngine>().Build(load.Input! with { MaxPrograms = int.MaxValue }).Programs
            .Select(p => new ProgramRow(p.StartsAt, p.EndsAt, p.ItemId, p.VersionId, p.InMs * TimeSpan.TicksPerMillisecond,
                p.OutMs * TimeSpan.TicksPerMillisecond, p.Role, p.EntryId, p.GroupId, p.Title)).ToList();

        var capped = await rig.RunAsync(channel.Id);
        var first = await rig.RowsAsync(channel.Id);
        var followUp = await rig.RunAsync(channel.Id);

        Assert.Equal((20_000L, true, 4L), (capped.Programs, capped.Capped, capped.Skipped));
        Assert.Equal(uncapped.Take(20_000), first);
        Assert.Equal((1_600L, false), (followUp.Programs, followUp.Capped));
        var all = await rig.RowsAsync(channel.Id);
        Timeline.AssertSame(uncapped, all, "capped run and follow-up");
        Assert.Equal(21_600, all.Count);
        Assert.Equal(900, all.Count(r => r.StartsAt < At(10, 30)));
        Assert.All(all, r => Assert.Equal((loop.Id, TimeSpan.FromSeconds(2), ProgramRole.Fallback), (r.ItemId!.Value, r.EndsAt - r.StartsAt, r.Role)));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task The_owner_view_decides_what_plays_and_lost_library_access_keeps_sources_and_clips_playing(DatabaseKind kind)
    {
        await using var rig = await ScheduleRig.StartAsync(kind, postgres, T);
        rig.HorizonHours = 6;
        var scene = new ScheduleScene();
        var shows = scene.Library(VideoTypeNames.Shows);
        var clips = scene.Library(VideoTypeNames.Clips);
        var show = scene.Show(shows, "Show");
        var season = scene.Season(shows, show, 1);
        var e1 = scene.Episode(shows, season, 1, 30, 12);
        var e2 = scene.Episode(shows, season, 2, 30, 16);
        var e3 = scene.Episode(shows, season, 3, 30, 12);
        var clip6 = scene.Clip(clips, "Ad 6", 10_000, 6, "ads");
        var clip18 = scene.Clip(clips, "Ad 18", 10_000, 18, "ads");
        await rig.SaveAsync(scene);
        var owner = await rig.UserAsync(12, shows.Id, clips.Id);
        var channel = scene.Channel(owner, T);
        scene.Entry(scene.Block(channel, ScheduleScene.EveryDay, 0), ScheduleSourceKind.Show, show.Id);
        scene.Filler(channel, scene.Preset(owner, FillerRole.PreRoll, "ads"));
        await rig.SaveAsync(scene);

        await AssertBuildAsync(rig, channel.Id, [e1.Id, e3.Id], [clip6.Id], 1, 12);

        await SetOwnerAsync(rig, channel.Id, rig.AdminId);
        await AssertBuildAsync(rig, channel.Id, [e1.Id, e2.Id, e3.Id], [clip6.Id, clip18.Id], 0, 18);

        await SetOwnerAsync(rig, channel.Id, owner);
        await using (var db = await rig.Host.ContextAsync())
            await db.UserLibraryAccess.Where(a => a.UserId == owner).ExecuteDeleteAsync(Ct);
        rig.Service<IItemVisibilityCache>().InvalidateUser(owner);
        await AssertBuildAsync(rig, channel.Id, [e1.Id, e3.Id], [clip6.Id], 1, 12);
    }

    private static async Task SetOwnerAsync(ScheduleRig rig, Guid channelId, Guid ownerId)
    {
        await using var db = await rig.Host.ContextAsync();
        await db.Channels.Where(c => c.Id == channelId).ExecuteUpdateAsync(u => u.SetProperty(c => c.OwnerUserId, ownerId), Ct);
    }

    /// <summary>A fresh build: the distinct content and pre-roll items, the skipped count and the stored rating.</summary>
    private static async Task AssertBuildAsync(ScheduleRig rig, Guid channelId, Guid[] content, Guid[] clips, long skipped, int rating)
    {
        await rig.ClearAsync(channelId);
        var outcome = await rig.RunAsync(channelId);
        var rows = await rig.RowsAsync(channelId);
        await using var db = await rig.Host.ContextAsync();
        Assert.Equal(content.Order(), rows.Where(r => r.Role == ProgramRole.Content).Select(r => r.ItemId!.Value).Distinct().Order());
        Assert.Equal(clips.Order(), rows.Where(r => r.Role == ProgramRole.PreRoll).Select(r => r.ItemId!.Value).Distinct().Order());
        Assert.Equal(skipped, outcome.Skipped);
        Assert.Equal(rating, await db.Channels.Where(c => c.Id == channelId).Select(c => c.AgeRating).SingleAsync(Ct));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task A_rebuild_publishes_programs_and_an_extend_appending_beyond_24_hours_publishes_nothing(DatabaseKind kind)
    {
        await using var rig = await ScheduleRig.StartAsync(kind, postgres, T);
        rig.HorizonHours = 48;
        var scene = new ScheduleScene();
        var movie = scene.Movie(scene.Library(VideoTypeNames.Movies), "Movie", 50, 12);
        var channel = scene.Channel(rig.AdminId, T);
        scene.Entry(scene.Block(channel, ScheduleScene.EveryDay, 0), ScheduleSourceKind.Movie, movie.Id);
        await rig.SaveAsync(scene);
        await rig.RunAsync(channel.Id);
        Assert.Equal([ChannelChange.Updated, ChannelChange.Removed, ChannelChange.Programs], rig.Events.Select(e => e.Change));
        Assert.Equal((12, false), (rig.Events.First().Audience!.AgeRating, rig.Events.First().Audience!.RatingStale));
        rig.Events.Clear();

        rig.Clock.Now = At(11, 0);
        var extend = await rig.RunAsync(channel.Id);
        Assert.True(extend.Programs > 0);
        Assert.Empty(rig.Events);

        var rebuild = await rig.RunAsync(channel.Id, ChannelScheduleOperation.RebuildFrom, At(11, 0));
        Assert.True(rebuild.Dropped > 0);
        Assert.Equal([(channel.Id, ChannelChange.Programs)], rig.Events.Select(e => (e.ChannelId, e.Change)));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task A_vanished_channel_and_a_disabled_owner_end_the_job_as_done_without_rows(DatabaseKind kind)
    {
        await using var rig = await ScheduleRig.StartAsync(kind, postgres, T);
        rig.HorizonHours = 6;
        var scene = new ScheduleScene();
        var movie = scene.Movie(scene.Library(VideoTypeNames.Movies), "Movie", 50);
        await rig.SaveAsync(scene);
        var disabled = await rig.UserAsync();
        await using (var db = await rig.Host.ContextAsync())
            await db.Users.Where(u => u.Id == disabled).ExecuteUpdateAsync(u => u.SetProperty(x => x.Disabled, true), Ct);
        var orphaned = scene.Channel(disabled, T);
        scene.Entry(scene.Block(orphaned, ScheduleScene.EveryDay, 0), ScheduleSourceKind.Movie, movie.Id);
        var deleted = scene.Channel(rig.AdminId, T);
        scene.Entry(scene.Block(deleted, ScheduleScene.EveryDay, 0), ScheduleSourceKind.Movie, movie.Id);
        await rig.SaveAsync(scene);

        var missing = await rig.RunJobAsync(Guid.CreateVersion7());
        var ownerless = await rig.RunJobAsync(orphaned.Id);

        Assert.Equal((JobState.Succeeded, 1L, 0L), (missing.State, JobResults.Read(missing.Result)![ChannelScheduleOutcome.VanishedCounter],
            JobResults.Read(missing.Result)![ChannelScheduleOutcome.ProgramsCounter]));
        Assert.Equal((JobState.Succeeded, 1L, 0L), (ownerless.State, JobResults.Read(ownerless.Result)![ChannelScheduleOutcome.OwnerMissingCounter],
            JobResults.Read(ownerless.Result)![ChannelScheduleOutcome.ProgramsCounter]));
        Assert.Empty(await rig.ProgramsAsync(orphaned.Id));
        Assert.Empty(await rig.PositionsAsync(orphaned.Id));
        await using (var db = await rig.Host.ContextAsync())
            Assert.True(await db.Channels.Where(c => c.Id == orphaned.Id).Select(c => c.RatingStale).SingleAsync(Ct));

        var load = await rig.Builder.LoadAsync(deleted.Id, ChannelScheduleOperation.Extend, null, Ct);
        var plan = rig.Builder.Build(load);
        Assert.NotEmpty(plan.Output!.Programs);
        await using (var db = await rig.Host.ContextAsync())
            await db.Channels.Where(c => c.Id == deleted.Id).ExecuteDeleteAsync(Ct);
        var vanished = await rig.Builder.PersistAsync(plan, Ct);

        Assert.Equal(1, vanished.Counters[ChannelScheduleOutcome.VanishedCounter]);
        Assert.Equal(0, vanished.Counters[ChannelScheduleOutcome.ProgramsCounter]);
        await using var check = await rig.Host.ContextAsync();
        Assert.False(await check.ChannelPrograms.AnyAsync(p => p.ChannelId == deleted.Id, Ct));
        Assert.False(await check.ChannelLibraries.AnyAsync(l => l.ChannelId == deleted.Id, Ct));
    }
}
