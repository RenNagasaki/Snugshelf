using System.Collections.Concurrent;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Time.Testing;
using Snugshelf.Core.Data;
using Snugshelf.Core.Entities;
using Snugshelf.Core.Events;
using Snugshelf.Core.Libraries;
using Snugshelf.Core.LiveTv;
using Snugshelf.Data;
using Snugshelf.IntegrationTests.Database;
using Snugshelf.IntegrationTests.Metadata;
using Snugshelf.IntegrationTests.Postgres;
using Snugshelf.LibraryTypes.Video;
using Snugshelf.Streaming.LiveTv.Schedule;
using Snugshelf.Streaming.LiveTv.Schedule.Triggers;

namespace Snugshelf.IntegrationTests.LiveTv.Schedule;

/// <summary>
/// The rating trigger path (plan <c>m6-schedule</c> T4): item events into the pending set, the processor under
/// <c>channel:{id}</c>, <c>RatingStale</c> only where a rise is possible, the audience events and one <c>RebuildFrom(now)</c>
/// per affected channel. Both providers.
/// </summary>
public sealed class TriggerTests(PostgresFixture postgres)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private sealed class RecordingRequests : IChannelScheduleRequests
    {
        public ConcurrentQueue<IReadOnlyList<ChannelScheduleRequest>> Calls { get; } = new();

        public Task RequestAsync(IReadOnlyCollection<ChannelScheduleRequest> requests, CancellationToken cancellationToken)
        {
            Calls.Enqueue([.. requests]);
            return Task.CompletedTask;
        }
    }

    private sealed class Rig : IAsyncDisposable
    {
        private Rig(ItemHost host, FakeTimeProvider clock, RecordingRequests requests)
        {
            Host = host;
            Clock = clock;
            Requests = requests;
            Bus.Subscribe<ChannelClientEvent>(Events.Enqueue);
        }

        public ItemHost Host { get; }

        public FakeTimeProvider Clock { get; }

        public RecordingRequests Requests { get; }

        public ConcurrentQueue<ChannelClientEvent> Events { get; } = new();

        public IEventBus Bus => Host.Host.Services.GetRequiredService<IEventBus>();

        public ChannelTriggerProcessor Processor => Host.Host.Services.GetRequiredService<ChannelTriggerProcessor>();

        public ChannelTriggerQueue Queue => Host.Host.Services.GetRequiredService<ChannelTriggerQueue>();

        public static async Task<Rig> StartAsync(DatabaseKind kind, PostgresFixture postgres)
        {
            var clock = new FakeTimeProvider(new DateTimeOffset(2026, 12, 2, 10, 0, 0, TimeSpan.Zero));
            var requests = new RecordingRequests();
            var host = await ItemHost.StartAsync(kind, postgres, s =>
            {
                s.AddSingleton<TimeProvider>(clock);
                s.AddSingleton<IChannelScheduleRequests>(requests);
            });
            return new Rig(host, clock, requests);
        }

        public async Task SaveAsync(ScheduleSeed seed)
        {
            await using var db = await Host.ContextAsync();
            await seed.SaveAsync(db);
        }

        public async Task<Channel> ChannelAsync(Guid id)
        {
            await using var db = await Host.ContextAsync();
            return await db.Channels.AsNoTracking().SingleAsync(c => c.Id == id, Ct);
        }

        public ChannelScheduleRequest Rebuild(Guid channelId) => new(channelId, ChannelScheduleOperation.RebuildFrom, Clock.GetUtcNow());

        public ValueTask DisposeAsync() => Host.DisposeAsync();
    }

    private sealed record ShowScene(Library Shows, Item Show, Item Season, Channel Channel);

    /// <summary>A channel rated 12 playing a show whose one episode is rated 12; the owner is the admin unless given.</summary>
    private static async Task<ShowScene> ShowChannelAsync(Rig rig, Guid? ownerId = null)
    {
        var seed = new ScheduleSeed();
        var shows = seed.Library(LibraryTypeNames.Shows);
        var show = seed.Item(shows, VideoKinds.Show, "Show");
        var season = seed.Item(shows, VideoKinds.Season, "Season 1", show, 1);
        seed.Playable(shows, VideoKinds.Episode, "E1", season, 1, rating: 12);
        var channel = seed.Channel(ownerId ?? rig.Host.AdminId, 1, ageRating: 12);
        seed.Entry(channel, ScheduleSourceKind.Show, show.Id);
        await rig.SaveAsync(seed);
        return new ShowScene(shows, show, season, channel);
    }

    private static async Task<Item> AddEpisodeAsync(Rig rig, ShowScene scene, int? rating)
    {
        var seed = new ScheduleSeed();
        var episode = seed.Item(scene.Shows, VideoKinds.Episode, "E2", scene.Season, 2, rating);
        seed.Version(episode);
        await rig.SaveAsync(seed);
        return episode;
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Episode_rated_16_into_a_12_channel_sets_stale_publishes_the_pair_and_requests_one_rebuild(DatabaseKind kind)
    {
        await using var rig = await Rig.StartAsync(kind, postgres);
        var scene = await ShowChannelAsync(rig);
        var episode = await AddEpisodeAsync(rig, scene, 16);

        rig.Bus.Publish(new ItemsChanged(scene.Shows.Id, [episode.Id]));
        await rig.Processor.ProcessPendingAsync(Ct);

        var stored = await rig.ChannelAsync(scene.Channel.Id);
        Assert.True(stored.RatingStale);
        Assert.Equal(12, stored.AgeRating);
        Assert.Equal(3, stored.Version);
        var events = rig.Events.ToList();
        Assert.Equal(2, events.Count);
        Assert.Equal(ChannelChange.Updated, events[0].Change);
        Assert.True(events[0].Audience!.RatingStale);
        Assert.Equal(ChannelChange.Removed, events[1].Change);
        Assert.False(events[1].Before!.RatingStale);
        Assert.True(events[1].Audience!.RatingStale);
        Assert.All(events, e => Assert.Equal(scene.Channel.Id, e.ChannelId));
        Assert.Equal([rig.Rebuild(scene.Channel.Id)], Assert.Single(rig.Requests.Calls));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Episode_rated_6_requests_a_rebuild_without_stale(DatabaseKind kind)
    {
        await using var rig = await Rig.StartAsync(kind, postgres);
        var scene = await ShowChannelAsync(rig);
        var episode = await AddEpisodeAsync(rig, scene, 6);

        rig.Bus.Publish(new ItemsChanged(scene.Shows.Id, [episode.Id]));
        await rig.Processor.ProcessPendingAsync(Ct);

        Assert.False((await rig.ChannelAsync(scene.Channel.Id)).RatingStale);
        Assert.Empty(rig.Events);
        Assert.Equal([rig.Rebuild(scene.Channel.Id)], Assert.Single(rig.Requests.Calls));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Unrated_episode_raises_only_a_channel_without_unrated_content(DatabaseKind kind)
    {
        await using var rig = await Rig.StartAsync(kind, postgres);
        var scene = await ShowChannelAsync(rig);
        var episode = await AddEpisodeAsync(rig, scene, null);

        rig.Bus.Publish(new ItemsChanged(scene.Shows.Id, [episode.Id]));
        await rig.Processor.ProcessPendingAsync(Ct);
        Assert.True((await rig.ChannelAsync(scene.Channel.Id)).RatingStale);

        await using (var db = await rig.Host.ContextAsync())
        {
            await db.Channels.Where(c => c.Id == scene.Channel.Id)
                .ExecuteUpdateAsync(u => u.SetProperty(c => c.RatingStale, false).SetProperty(c => c.HasUnrated, true), Ct);
        }
        rig.Bus.Publish(new ItemsChanged(scene.Shows.Id, [episode.Id]));
        await rig.Processor.ProcessPendingAsync(Ct);
        Assert.False((await rig.ChannelAsync(scene.Channel.Id)).RatingStale);
        Assert.Equal(2, rig.Requests.Calls.Count);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Episode_above_the_owners_limit_cannot_raise_the_rating(DatabaseKind kind)
    {
        await using var rig = await Rig.StartAsync(kind, postgres);
        var ownerId = await rig.Host.AddUserAsync();
        await using (var db = await rig.Host.ContextAsync())
            await db.Users.Where(u => u.Id == ownerId).ExecuteUpdateAsync(u => u.SetProperty(x => x.MaxAge, 12), Ct);
        var scene = await ShowChannelAsync(rig, ownerId);
        var episode = await AddEpisodeAsync(rig, scene, 16);

        rig.Bus.Publish(new ItemsChanged(scene.Shows.Id, [episode.Id]));
        await rig.Processor.ProcessPendingAsync(Ct);

        Assert.False((await rig.ChannelAsync(scene.Channel.Id)).RatingStale);
        Assert.Empty(rig.Events);
        Assert.Equal([rig.Rebuild(scene.Channel.Id)], Assert.Single(rig.Requests.Calls));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Clip_tag_change_adding_an_18_clip_sets_stale(DatabaseKind kind)
    {
        await using var rig = await Rig.StartAsync(kind, postgres);
        var seed = new ScheduleSeed();
        var clips = seed.Library(LibraryTypeNames.Clips);
        seed.Clip(clips, "Old", 12, "ads");
        var channel = seed.Channel(rig.Host.AdminId, 1, ageRating: 12);
        var other = seed.Channel(rig.Host.AdminId, 2, ageRating: 12);
        seed.Preset(rig.Host.AdminId, null, "ads", channel);
        seed.Preset(rig.Host.AdminId, null, "night", other);
        await rig.SaveAsync(seed);
        var clip = seed.Clip(clips, "New", 18, "ads");
        await rig.SaveAsync(seed);

        rig.Bus.Publish(new ClipTagsChanged([clip.Id]));
        await rig.Processor.ProcessPendingAsync(Ct);

        Assert.True((await rig.ChannelAsync(channel.Id)).RatingStale);
        Assert.False((await rig.ChannelAsync(other.Id)).RatingStale);
        Assert.Equal([rig.Rebuild(channel.Id)], Assert.Single(rig.Requests.Calls));
        Assert.Equal([ChannelChange.Updated, ChannelChange.Removed], rig.Events.Select(e => e.Change));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Item_of_an_unrelated_library_does_nothing(DatabaseKind kind)
    {
        await using var rig = await Rig.StartAsync(kind, postgres);
        var scene = await ShowChannelAsync(rig);
        var seed = new ScheduleSeed();
        var movies = seed.Library(LibraryTypeNames.Movies);
        var movie = seed.Playable(movies, VideoKinds.Movie, "Movie", rating: 18);
        await rig.SaveAsync(seed);

        rig.Bus.Publish(new ItemsChanged(movies.Id, [movie.Id]));
        await rig.Processor.ProcessPendingAsync(Ct);

        Assert.False((await rig.ChannelAsync(scene.Channel.Id)).RatingStale);
        Assert.Empty(rig.Events);
        Assert.Empty(rig.Requests.Calls);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Removed_and_merged_items_reach_channels_through_entries_playlists_and_programs(DatabaseKind kind)
    {
        await using var rig = await Rig.StartAsync(kind, postgres);
        var seed = new ScheduleSeed();
        var movies = seed.Library(LibraryTypeNames.Movies);
        var removed = seed.Item(movies, VideoKinds.Movie, "Removed", rating: 18, removedAt: ScheduleSeed.T0);
        var listed = seed.Playable(movies, VideoKinds.Movie, "Listed", rating: 6);
        var scheduled = seed.Playable(movies, VideoKinds.Movie, "Scheduled", rating: 6);
        var byEntry = seed.Channel(rig.Host.AdminId, 1, ageRating: 12);
        seed.Entry(byEntry, ScheduleSourceKind.Movie, removed.Id);
        var byPlaylist = seed.Channel(rig.Host.AdminId, 2, ageRating: 12);
        seed.Entry(byPlaylist, ScheduleSourceKind.Playlist, playlistId: seed.Playlist(rig.Host.AdminId, listed).Id);
        var byProgram = seed.Channel(rig.Host.AdminId, 3, ageRating: 12);
        var ended = seed.Channel(rig.Host.AdminId, 4, ageRating: 12);
        await rig.SaveAsync(seed);
        var now = rig.Clock.GetUtcNow();
        await using (var db = await rig.Host.ContextAsync())
        {
            db.ChannelPrograms.AddRange(
                new ChannelProgram { ChannelId = byProgram.Id, ItemId = scheduled.Id, StartsAt = now.AddMinutes(-5), EndsAt = now.AddMinutes(25), Title = "S" },
                new ChannelProgram { ChannelId = ended.Id, ItemId = scheduled.Id, StartsAt = now.AddMinutes(-30), EndsAt = now, Title = "S" });
            await db.SaveChangesAsync(Ct);
        }

        rig.Bus.Publish(new ItemsRemoved(movies.Id, [removed.Id]));
        rig.Bus.Publish(new ItemsMerged(movies.Id, [new MergedItem(Guid.CreateVersion7(), listed.Id), new MergedItem(Guid.CreateVersion7(), scheduled.Id)]));
        await rig.Processor.ProcessPendingAsync(Ct);

        var expected = new[] { byEntry.Id, byPlaylist.Id, byProgram.Id }.Order().Select(rig.Rebuild);
        Assert.Equal(expected, Assert.Single(rig.Requests.Calls));
        Assert.Empty(rig.Events);
        Assert.False((await rig.ChannelAsync(byEntry.Id)).RatingStale);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Processor_waits_for_a_held_channel_lock_and_flags_after_the_jobs_commit(DatabaseKind kind)
    {
        await using var rig = await Rig.StartAsync(kind, postgres);
        var scene = await ShowChannelAsync(rig);
        var episode = await AddEpisodeAsync(rig, scene, 16);
        await using (var db = await rig.Host.ContextAsync())
            await db.Channels.Where(c => c.Id == scene.Channel.Id).ExecuteUpdateAsync(u => u.SetProperty(c => c.RatingStale, true), Ct);
        var locks = rig.Host.Host.Services.GetRequiredService<IJobLock>();
        var held = await locks.AcquireAsync(JobLockKeys.Channel(scene.Channel.Id), Ct);

        rig.Bus.Publish(new ItemsChanged(scene.Shows.Id, [episode.Id]));
        var processing = rig.Processor.ProcessPendingAsync(Ct);
        await using (var job = await rig.Host.ContextAsync())
        {
            Assert.True(await ChannelRatingCalculator.ApplyAsync(job, scene.Channel.Id, new ChannelRating(12, false, []), Ct));
        }
        Assert.False(processing.IsCompleted);
        Assert.False((await rig.ChannelAsync(scene.Channel.Id)).RatingStale);
        Assert.Empty(rig.Requests.Calls);
        await held.DisposeAsync();
        await processing;

        Assert.True((await rig.ChannelAsync(scene.Channel.Id)).RatingStale);
        Assert.Equal([rig.Rebuild(scene.Channel.Id)], Assert.Single(rig.Requests.Calls));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Collapsed_set_flags_every_channel_using_the_library(DatabaseKind kind)
    {
        await using var rig = await Rig.StartAsync(kind, postgres);
        var scene = await ShowChannelAsync(rig);
        var seed = new ScheduleSeed();
        var movies = seed.Library(LibraryTypeNames.Movies);
        var unrelated = seed.Channel(rig.Host.AdminId, 2, ageRating: 18, hasUnrated: true);
        seed.Entry(unrelated, ScheduleSourceKind.Movie, seed.Playable(movies, VideoKinds.Movie, "M").Id);
        await rig.SaveAsync(seed);
        await using (var db = await rig.Host.ContextAsync())
        {
            await db.Channels.Where(c => c.Id == scene.Channel.Id)
                .ExecuteUpdateAsync(u => u.SetProperty(c => c.AgeRating, 18).SetProperty(c => c.HasUnrated, true), Ct);
        }

        rig.Queue.Add(scene.Shows.Id, Enumerable.Range(0, ChannelTriggerQueue.MaxItems + 1).Select(_ => Guid.CreateVersion7()).ToList());
        await rig.Processor.ProcessPendingAsync(Ct);

        Assert.True((await rig.ChannelAsync(scene.Channel.Id)).RatingStale);
        Assert.False((await rig.ChannelAsync(unrelated.Id)).RatingStale);
        Assert.Equal([rig.Rebuild(scene.Channel.Id)], Assert.Single(rig.Requests.Calls));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Background_service_drains_the_set_after_the_quiet_time(DatabaseKind kind)
    {
        await using var rig = await Rig.StartAsync(kind, postgres);
        var scene = await ShowChannelAsync(rig);
        var episode = await AddEpisodeAsync(rig, scene, 16);

        rig.Bus.Publish(new ItemsChanged(scene.Shows.Id, [episode.Id]));
        var deadline = DateTime.UtcNow + ItemHost.Wait;
        while (rig.Requests.Calls.IsEmpty)
        {
            Assert.True(DateTime.UtcNow < deadline, "the trigger service did not drain the set");
            rig.Clock.Advance(TimeSpan.FromSeconds(1));
            await Task.Delay(20, Ct);
        }
        await rig.Processor.ProcessPendingAsync(Ct);

        Assert.True((await rig.ChannelAsync(scene.Channel.Id)).RatingStale);
        Assert.Single(rig.Requests.Calls);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Every_item_event_lands_in_the_pending_set(DatabaseKind kind)
    {
        await using var rig = await Rig.StartAsync(kind, postgres);
        var library = Guid.CreateVersion7();
        var ids = Enumerable.Range(0, 6).Select(_ => Guid.CreateVersion7()).ToArray();

        rig.Bus.Publish(new ItemsScanned(library, [ids[0]]));
        rig.Bus.Publish(new ItemsChanged(library, [ids[1], ids[0]]));
        rig.Bus.Publish(new ItemsRemoved(library, [ids[2]]));
        rig.Bus.Publish(new ItemsMerged(library, [new MergedItem(ids[5], ids[3])]));
        rig.Bus.Publish(new ClipTagsChanged([ids[4]]));
        var batch = rig.Queue.Take();

        Assert.Equal(ids[..5].Order(), batch.ItemIds.Order());
        Assert.Empty(batch.LibraryIds);
        Assert.False(batch.AnyClipLibrary);
        Assert.True(rig.Queue.Take().IsEmpty);
    }

    [Fact]
    public void Queue_collapses_to_libraries_above_10000_ids_until_taken()
    {
        using var queue = new ChannelTriggerQueue();
        var shows = Guid.CreateVersion7();
        var movies = Guid.CreateVersion7();
        var later = Guid.CreateVersion7();

        queue.Add(movies, Enumerable.Range(0, 5000).Select(_ => Guid.CreateVersion7()).ToList());
        queue.Add(null, [Guid.CreateVersion7()]);
        queue.Add(shows, Enumerable.Range(0, 4999).Select(_ => Guid.CreateVersion7()).ToList());
        Assert.Equal(ChannelTriggerQueue.MaxItems, queue.Take().ItemIds.Count);

        queue.Add(movies, Enumerable.Range(0, 5000).Select(_ => Guid.CreateVersion7()).ToList());
        queue.Add(null, [Guid.CreateVersion7()]);
        queue.Add(shows, Enumerable.Range(0, 5000).Select(_ => Guid.CreateVersion7()).ToList());
        queue.Add(later, [Guid.CreateVersion7()]);
        var collapsed = queue.Take();

        Assert.Empty(collapsed.ItemIds);
        Assert.Equal(new[] { shows, movies, later }.Order(), collapsed.LibraryIds.Order());
        Assert.True(collapsed.AnyClipLibrary);
        queue.Add(movies, [later]);
        var fresh = queue.Take();
        Assert.Equal([later], fresh.ItemIds);
        Assert.Empty(fresh.LibraryIds);
    }
}
