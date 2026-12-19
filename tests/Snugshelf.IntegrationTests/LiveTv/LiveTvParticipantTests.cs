using System.Collections.Concurrent;
using System.Net;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Time.Testing;
using Snugshelf.Core.Data;
using Snugshelf.Core.Entities;
using Snugshelf.Core.Items;
using Snugshelf.Core.Jobs;
using Snugshelf.Core.Libraries;
using Snugshelf.Core.LiveTv;
using Snugshelf.Core.Playback;
using Snugshelf.Data;
using Snugshelf.Data.Items;
using Snugshelf.Data.Playback;
using Snugshelf.IntegrationTests.Database;
using Snugshelf.IntegrationTests.Metadata;
using Snugshelf.IntegrationTests.Postgres;
using Snugshelf.LibraryTypes.Video;
using Snugshelf.Server.Api;

namespace Snugshelf.IntegrationTests.LiveTv;

/// <summary>
/// Live TV rows in hard deletion, <c>library-delete</c>, merge and user deletion (D136 "Hard deletion, merge, user
/// deletion"), and the rebuild requests that reach <see cref="IChannelScheduleRequests"/> after the commit. Both providers.
/// </summary>
public sealed class LiveTvParticipantTests(PostgresFixture postgres)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    /// <summary>Records every call of <see cref="IChannelScheduleRequests.RequestAsync"/>.</summary>
    private sealed class RecordingRequests : IChannelScheduleRequests
    {
        public ConcurrentQueue<IReadOnlyList<ChannelScheduleRequest>> Calls { get; } = new();

        public IEnumerable<ChannelScheduleRequest> All => Calls.SelectMany(c => c);

        public Task RequestAsync(IReadOnlyCollection<ChannelScheduleRequest> requests, CancellationToken cancellationToken)
        {
            Calls.Enqueue([.. requests]);
            return Task.CompletedTask;
        }
    }

    /// <summary>Registered after Live TV: forces a rollback after every other participant applied its changes.</summary>
    private sealed class FailingParticipant : IItemPurgeParticipant
    {
        public string Module => "failing";

        public Task<IReadOnlyList<string>> LockKeysAsync(SnugshelfDbContext db, PurgeReason reason, Guid libraryId, CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyList<string>>([]);

        public Task<PurgeRefusal?> CheckAsync(SnugshelfDbContext db, PurgeBatch batch, CancellationToken cancellationToken) =>
            Task.FromResult<PurgeRefusal?>(null);

        public Task<PurgeCounters> ApplyAsync(SnugshelfDbContext db, PurgeBatch batch, CancellationToken cancellationToken) =>
            throw new InvalidOperationException("forced rollback");
    }

    private sealed class HeldJob(string kind) : IJobHandler
    {
        public string Kind => kind;

        public Task RunAsync(IJobContext context, CancellationToken cancellationToken) => Task.Delay(Timeout.Infinite, cancellationToken);
    }

    /// <summary>Host with a fixed clock and, unless <c>record</c> is false, the recording requests instead of the real ones.</summary>
    private sealed class Rig : IAsyncDisposable
    {
        private readonly Action<IServiceCollection> _services;

        private Rig(ItemHost host, FakeTimeProvider clock, RecordingRequests requests, Action<IServiceCollection> services)
        {
            Host = host;
            Clock = clock;
            Requests = requests;
            _services = services;
        }

        public ItemHost Host { get; private set; }

        public FakeTimeProvider Clock { get; }

        public RecordingRequests Requests { get; }

        public DateTimeOffset Now => Clock.GetUtcNow();

        public IServiceProvider Services => Host.Host.Services;

        public static async Task<Rig> StartAsync(DatabaseKind kind, PostgresFixture postgres, bool record = true, Action<IServiceCollection>? extra = null)
        {
            var clock = new FakeTimeProvider(SnugshelfDbContext.TruncateToMicroseconds(DateTimeOffset.UtcNow));
            var requests = new RecordingRequests();
            void Services(IServiceCollection s)
            {
                s.AddSingleton<TimeProvider>(clock);
                if (record)
                    s.AddSingleton<IChannelScheduleRequests>(requests);
                extra?.Invoke(s);
            }
            return new Rig(await ItemHost.StartAsync(kind, postgres, Services), clock, requests, Services);
        }

        /// <summary>Same database, new host: the session register loads the open sessions inserted directly.</summary>
        public async Task RestartAsync() => Host = await Host.RestartAsync(_services);

        public ValueTask DisposeAsync() => Host.DisposeAsync();
    }

    private sealed record Movies(Guid LibraryId, Item A, Guid VersionA, Item B, Guid VersionB);

    private static async Task<Movies> AddMoviesAsync(Rig rig, bool removeA = true)
    {
        var folder = rig.Host.Folder("movies");
        var library = await rig.Host.CreateLibraryAsync("Movies", ItemHost.Movies, folder);
        var a = await rig.Host.AddItemAsync(library.Id, VideoKinds.Movie, "A", file: Path.Combine(folder, "a.mkv"), removedAt: removeA ? rig.Now : null);
        var b = await rig.Host.AddItemAsync(library.Id, VideoKinds.Movie, "B", file: Path.Combine(folder, "b.mkv"));
        await using var db = await rig.Host.ContextAsync();
        var versions = await db.MediaVersions.Where(v => v.ItemId == a.Id || v.ItemId == b.Id).ToDictionaryAsync(v => v.ItemId, v => v.Id, Ct);
        return new Movies(library.Id, a, versions[a.Id], b, versions[b.Id]);
    }

    private static Channel NewChannel(Guid ownerId, int number, DateTimeOffset createdAt) => new()
    {
        Number = number,
        Name = $"Channel {number}",
        OwnerUserId = ownerId,
        Visibility = ChannelVisibility.AllUsers,
        Playback = ChannelPlayback.Default,
        Seed = 7,
        Epoch = createdAt,
        TimeZone = "UTC",
        ProfileKey = "1080p",
        CreatedAt = createdAt,
        UpdatedAt = createdAt,
    };

    /// <summary>A channel with one block and one entry per source item, in this order.</summary>
    private static (Channel Channel, ScheduleBlock Block, List<ScheduleEntry> Entries) AddChannel(SnugshelfDbContext db, Guid ownerId, int number,
        DateTimeOffset createdAt, Guid[]? sources = null, Guid? id = null)
    {
        var channel = NewChannel(ownerId, number, createdAt);
        if (id is { } fixedId)
            channel.Id = fixedId;
        sources ??= [];
        var block = new ScheduleBlock { ChannelId = channel.Id, Index = 0, Days = WeekDays.Monday, StartLocal = new TimeOnly(20, 0) };
        var entries = sources.Select((source, index) => new ScheduleEntry
        {
            BlockId = block.Id, Index = index, SourceKind = ScheduleSourceKind.Movie, SourceItemId = source,
            Order = ScheduleOrder.Chronological, PlayMode = SchedulePlayMode.One,
        }).ToList();
        db.Channels.Add(channel);
        db.ScheduleBlocks.Add(block);
        db.ScheduleEntries.AddRange(entries);
        db.SourcePositions.AddRange(entries.Select(e => new SourcePosition { EntryId = e.Id, RoundStartedAt = createdAt, UpdatedAt = createdAt }));
        return (channel, block, entries);
    }

    private static ChannelProgram Program(Guid channelId, Guid? itemId, Guid? versionId, DateTimeOffset startsAt, DateTimeOffset endsAt,
        Guid? entryId = null) => new()
    {
        ChannelId = channelId, ItemId = itemId, MediaVersionId = versionId, StartsAt = startsAt, EndsAt = endsAt, EntryId = entryId,
        OutPointTicks = (endsAt - startsAt).Ticks, Role = ProgramRole.Content, Title = "Program",
    };

    private static async Task<Guid> AddDeviceAsync(SnugshelfDbContext db, Guid userId, DateTimeOffset now)
    {
        var device = new Device { UserId = userId, Name = "TV", Platform = "web", CreatedAt = now, LastSeenAt = now };
        db.Devices.Add(device);
        await db.SaveChangesAsync(Ct);
        return device.Id;
    }

    private static PlaybackSession OpenSession(Guid userId, Guid deviceId, Guid itemId, Guid versionId, DateTimeOffset now, Guid? channelId) => new()
    {
        UserId = userId, DeviceId = deviceId, ItemId = itemId, MediaVersionId = versionId, Mode = PlaybackMode.DirectPlay,
        Role = PlaybackSessionRole.Normal, ChannelId = channelId, StartedAt = now, LastStreamedAt = now,
    };

    private static IItemPurger Purger(Rig rig) => rig.Services.GetRequiredService<IItemPurger>();

    private static IEnumerable<ChannelScheduleRequest> ByChannel(IEnumerable<ChannelScheduleRequest> requests) => requests.OrderBy(r => r.ChannelId);

    /// <summary>
    /// The purge scenario: <c>c1</c> has entries on A and B and plays A now, <c>c2</c> only knows B, <c>c3</c> plays B now
    /// and A later. An open channel session of another user on A (via <c>c1</c>).
    /// </summary>
    private sealed record PurgeScene(Movies Movies, Guid C1, Guid C2, Guid C3, Guid SessionId, DateTimeOffset Now);

    private static async Task<PurgeScene> SeedPurgeSceneAsync(Rig rig, bool channelSession = true)
    {
        var m = await AddMoviesAsync(rig);
        var now = rig.Now;
        var viewer = await rig.Host.AddUserAsync();
        await using var db = await rig.Host.ContextAsync();
        var device = await AddDeviceAsync(db, viewer, now);
        var (c1, _, e1) = AddChannel(db, rig.Host.AdminId, 1, now, [m.A.Id, m.B.Id]);
        var (c2, _, e2) = AddChannel(db, rig.Host.AdminId, 2, now, [m.B.Id]);
        var (c3, _, e3) = AddChannel(db, rig.Host.AdminId, 3, now, [m.B.Id]);
        db.ChannelPrograms.AddRange(
            Program(c1.Id, m.A.Id, m.VersionA, now.AddHours(-3), now.AddHours(-2), e1[0].Id),
            Program(c1.Id, m.A.Id, m.VersionA, now.AddMinutes(-30), now.AddMinutes(30), e1[0].Id),
            Program(c1.Id, m.B.Id, m.VersionB, now.AddMinutes(30), now.AddHours(2), e1[1].Id),
            Program(c1.Id, m.A.Id, m.VersionA, now.AddHours(2), now.AddHours(3), e1[0].Id),
            Program(c2.Id, m.B.Id, m.VersionB, now.AddMinutes(-30), now.AddMinutes(30), e2[0].Id),
            Program(c2.Id, m.B.Id, m.VersionB, now.AddMinutes(30), now.AddHours(2), e2[0].Id),
            Program(c3.Id, m.B.Id, m.VersionB, now.AddMinutes(-30), now.AddMinutes(30), e3[0].Id),
            Program(c3.Id, m.A.Id, m.VersionA, now.AddMinutes(30), now.AddHours(2)));
        db.ClipTags.Add(new ClipTag { ItemId = m.A.Id, Tag = "ident", Source = ClipTagSource.Folder });
        var session = OpenSession(viewer, device, m.A.Id, m.VersionA, now, channelSession ? c1.Id : null);
        db.PlaybackSessions.Add(session);
        await db.SaveChangesAsync(Ct);
        return new PurgeScene(m, c1.Id, c2.Id, c3.Id, session.Id, now);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Item_purge_ends_the_channel_session_clears_affected_channels_and_requests_one_rebuild_each_after_the_commit(DatabaseKind kind)
    {
        await using var rig = await Rig.StartAsync(kind, postgres);
        var scene = await SeedPurgeSceneAsync(rig);
        await rig.RestartAsync();
        var a = scene.Movies.A.Id;
        var b = scene.Movies.B.Id;

        await using (var db = await rig.Host.ContextAsync())
        {
            var livetv = rig.Services.GetServices<IItemPurgeParticipant>().Single(p => p.Module == "livetv");
            var keys = await livetv.LockKeysAsync(db, PurgeReason.ItemPurge, scene.Movies.LibraryId, Ct);
            Assert.Equal(new[] { scene.C1, scene.C2, scene.C3 }.Select(JobLockKeys.Channel).Order(StringComparer.Ordinal),
                keys.Order(StringComparer.Ordinal));
        }
        Assert.Null(await Purger(rig).CheckItemAsync(a, Ct));

        var result = await Purger(rig).PurgeItemAsync(a, rig.Host.AdminId, Ct);

        Assert.True(result.Succeeded, result.Refusal?.Code);
        Assert.Equal(1, result.Counters["livetv.entries"]);
        Assert.Equal(4, result.Counters["livetv.programs"]);
        Assert.Equal(2, result.Counters["livetv.channels"]);
        Assert.Equal(1, result.Counters["streaming.revokedSessions"]);
        var call = Assert.Single(rig.Requests.Calls);
        Assert.Equal(
            ByChannel([new(scene.C1, ChannelScheduleOperation.RebuildFrom, scene.Now), new(scene.C3, ChannelScheduleOperation.RebuildFrom, scene.Now)]),
            ByChannel(call));
        var liveness = await rig.Services.GetRequiredService<ISessionRegistry>().CheckAsync(scene.SessionId, Ct);
        Assert.Equal(SessionLivenessState.Ended, liveness.State);
        Assert.Equal(SessionEndReason.Revoked, liveness.EndReason);

        await using var check = await rig.Host.ContextAsync();
        Assert.False(await check.PlaybackSessions.AnyAsync(Ct));
        Assert.False(await check.ScheduleEntries.AnyAsync(e => e.SourceItemId == a, Ct));
        Assert.Equal(3, await check.ScheduleEntries.CountAsync(e => e.SourceItemId == b, Ct));
        Assert.Equal(3, await check.SourcePositions.CountAsync(Ct));
        Assert.False(await check.ClipTags.AnyAsync(Ct));
        var c1 = await check.ChannelPrograms.Where(p => p.ChannelId == scene.C1).OrderBy(p => p.StartsAt).ToListAsync(Ct);
        Assert.Equal([scene.Now.AddHours(-3), scene.Now.AddMinutes(-30)], c1.Select(p => p.StartsAt));
        Assert.All(c1, p => Assert.Null(p.ItemId));
        Assert.All(c1, p => Assert.Null(p.MediaVersionId));
        var c3 = Assert.Single(await check.ChannelPrograms.Where(p => p.ChannelId == scene.C3).ToListAsync(Ct));
        Assert.Equal((b, scene.Movies.VersionB, scene.Now.AddMinutes(-30)), (c3.ItemId, c3.MediaVersionId, c3.StartsAt));
        Assert.Equal(2, await check.ChannelPrograms.CountAsync(p => p.ChannelId == scene.C2 && p.ItemId == b, Ct));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Item_purge_still_refuses_a_session_without_channel(DatabaseKind kind)
    {
        await using var rig = await Rig.StartAsync(kind, postgres);
        var scene = await SeedPurgeSceneAsync(rig, channelSession: false);

        Assert.Equal(PlaybackDataErrors.ItemInUse, (await Purger(rig).CheckItemAsync(scene.Movies.A.Id, Ct))?.Code);
        var result = await Purger(rig).PurgeItemAsync(scene.Movies.A.Id, rig.Host.AdminId, Ct);

        Assert.Equal(PlaybackDataErrors.ItemInUse, result.Refusal?.Code);
        Assert.Empty(rig.Requests.Calls);
        await using var check = await rig.Host.ContextAsync();
        Assert.Equal(8, await check.ChannelPrograms.CountAsync(Ct));
        Assert.True(await check.ScheduleEntries.AnyAsync(e => e.SourceItemId == scene.Movies.A.Id, Ct));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task A_rolled_back_purge_requests_no_rebuild(DatabaseKind kind)
    {
        await using var rig = await Rig.StartAsync(kind, postgres, extra: s => s.AddSingleton<IItemPurgeParticipant, FailingParticipant>());
        var scene = await SeedPurgeSceneAsync(rig);

        await Assert.ThrowsAsync<InvalidOperationException>(() => Purger(rig).PurgeItemAsync(scene.Movies.A.Id, rig.Host.AdminId, Ct));

        Assert.Empty(rig.Requests.Calls);
        await using var check = await rig.Host.ContextAsync();
        Assert.Equal(8, await check.ChannelPrograms.CountAsync(Ct));
        Assert.Equal(2, await check.ChannelPrograms.CountAsync(p => p.ChannelId == scene.C1 && p.ItemId == scene.Movies.A.Id
            && p.StartsAt <= scene.Now, Ct));
        Assert.True(await check.ScheduleEntries.AnyAsync(e => e.SourceItemId == scene.Movies.A.Id, Ct));
        Assert.True(await check.PlaybackSessions.AnyAsync(s => s.Id == scene.SessionId && s.EndedAt == null, Ct));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Without_a_channel_schedule_handler_no_job_is_queued(DatabaseKind kind)
    {
        // m6-schedule registers the real handler; removing it restores the state this guard is about.
        await using var rig = await Rig.StartAsync(kind, postgres, record: false,
            extra: s => s.Remove(s.Single(d => d.ImplementationType == typeof(Streaming.LiveTv.Schedule.Jobs.ChannelScheduleJobHandler))));
        var scene = await SeedPurgeSceneAsync(rig);

        var result = await Purger(rig).PurgeItemAsync(scene.Movies.A.Id, rig.Host.AdminId, Ct);

        Assert.True(result.Succeeded, result.Refusal?.Code);
        Assert.False(rig.Services.GetRequiredService<IJobScheduler>().CanRun(JobKinds.ChannelSchedule));
        await using var check = await rig.Host.ContextAsync();
        Assert.False(await check.Jobs.AnyAsync(j => j.Kind == JobKinds.ChannelSchedule, Ct));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task With_a_channel_schedule_handler_one_job_per_affected_channel_is_queued(DatabaseKind kind)
    {
        await using var rig = await Rig.StartAsync(kind, postgres, record: false,
            extra: s => s.AddSingleton<IJobHandler>(new HeldJob(JobKinds.ChannelSchedule)));
        var scene = await SeedPurgeSceneAsync(rig);

        var result = await Purger(rig).PurgeItemAsync(scene.Movies.A.Id, rig.Host.AdminId, Ct);

        Assert.True(result.Succeeded, result.Refusal?.Code);
        await using var check = await rig.Host.ContextAsync();
        var jobs = await check.Jobs.AsNoTracking().Where(j => j.Kind == JobKinds.ChannelSchedule).ToListAsync(Ct);
        Assert.Equal(new[] { scene.C1, scene.C3 }.Order(), jobs.Select(j => j.TargetId!.Value).Order());
        Assert.All(jobs, j => Assert.Equal(JobTargetTypes.Channel, j.TargetType));
        Assert.All(jobs, j => Assert.Equal(new ChannelScheduleJobParameters(ChannelScheduleOperation.RebuildFrom, scene.Now),
            JsonSerializer.Deserialize<ChannelScheduleJobParameters>(j.Parameters, JobJson.Options)));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Library_delete_is_not_refused_by_a_channel_session_and_marks_source_and_clip_channels_stale(DatabaseKind kind)
    {
        await using var rig = await Rig.StartAsync(kind, postgres);
        var m = await AddMoviesAsync(rig, removeA: false);
        var now = rig.Now;
        Guid c1, c2, c3, clipLibrary, preset;
        await using (var db = await rig.Host.ContextAsync())
        {
            var device = await AddDeviceAsync(db, rig.Host.AdminId, now);
            var clips = new Library { Name = "Clips", Type = LibraryTypeNames.Clips, CreatedAt = now };
            db.Libraries.Add(clips);
            var source = AddChannel(db, rig.Host.AdminId, 1, now, [m.A.Id]);
            db.ChannelLibraries.Add(new ChannelLibrary { ChannelId = source.Channel.Id, LibraryId = m.LibraryId });
            db.ChannelPrograms.Add(Program(source.Channel.Id, m.A.Id, m.VersionA, now.AddMinutes(-30), now.AddMinutes(30), source.Entries[0].Id));
            var filler = AddChannel(db, rig.Host.AdminId, 2, now);
            var fallback = new FillerPreset
            {
                OwnerUserId = rig.Host.AdminId, Name = "Fallback", Role = FillerRole.Fallback, ClipLibraryId = clips.Id, CreatedAt = now, UpdatedAt = now,
            };
            db.FillerPresets.Add(fallback);
            db.ChannelFillers.Add(new ChannelFiller { ChannelId = filler.Channel.Id, Role = FillerRole.Fallback, FillerPresetId = fallback.Id });
            var other = AddChannel(db, rig.Host.AdminId, 3, now);
            db.PlaybackSessions.Add(OpenSession(rig.Host.AdminId, device, m.A.Id, m.VersionA, now, source.Channel.Id));
            await db.SaveChangesAsync(Ct);
            (c1, c2, c3, clipLibrary, preset) = (source.Channel.Id, filler.Channel.Id, other.Channel.Id, clips.Id, fallback.Id);
        }

        var accepted = await rig.Host.ReadAsync<JobAccepted>(await rig.Host.SendAsync(HttpMethod.Delete, $"/libraries/{m.LibraryId}"), HttpStatusCode.Accepted);
        await rig.Host.WaitForJobAsync(accepted.JobId);

        await using (var check = await rig.Host.ContextAsync())
        {
            var stale = await check.Channels.Where(c => c.RatingStale).Select(c => c.Id).ToListAsync(Ct);
            Assert.Equal([c1], stale);
            Assert.False(await check.PlaybackSessions.AnyAsync(Ct));
            Assert.False(await check.ChannelLibraries.AnyAsync(Ct));
            Assert.False(await check.ScheduleEntries.AnyAsync(e => e.SourceItemId != null, Ct));
        }
        Assert.Equal([c1], rig.Requests.All.Select(r => r.ChannelId).Distinct());
        Assert.All(rig.Requests.All, r => Assert.Equal((ChannelScheduleOperation.RebuildFrom, (DateTimeOffset?)now), (r.Operation, r.At)));

        await using (var db = await rig.Host.ContextAsync())
            await db.Libraries.Where(l => l.Id == clipLibrary).ExecuteUpdateAsync(u => u.SetProperty(l => l.DeletingAt, now), Ct);
        var clipsDeleted = await Purger(rig).DeleteLibraryAsync(clipLibrary, _ => { }, Ct);

        Assert.True(clipsDeleted.Succeeded, clipsDeleted.Refusal?.Code);
        Assert.Equal(1, clipsDeleted.Counters["livetv.channels"]);
        Assert.Equal(new ChannelScheduleRequest(c2, ChannelScheduleOperation.RebuildFrom, now), Assert.Single(rig.Requests.Calls.Last()));
        await using var final = await rig.Host.ContextAsync();
        Assert.Equal(new[] { c1, c2 }.Order(), (await final.Channels.Where(c => c.RatingStale).Select(c => c.Id).ToListAsync(Ct)).Order());
        Assert.False(await final.Channels.AnyAsync(c => c.Id == c3 && c.RatingStale, Ct));
        Assert.False(await final.FillerPresets.AnyAsync(p => p.Id == preset, Ct));
        Assert.False(await final.ChannelFillers.AnyAsync(Ct));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Merge_moves_entries_and_every_program_to_the_target_and_unites_clip_tags(DatabaseKind kind)
    {
        await using var rig = await Rig.StartAsync(kind, postgres);
        var m = await AddMoviesAsync(rig, removeA: false);
        var now = rig.Now;
        var (target, source) = (m.A.Id, m.B.Id);
        Guid channelId;
        await using (var db = await rig.Host.ContextAsync())
        {
            var (channel, _, entries) = AddChannel(db, rig.Host.AdminId, 1, now, [source, target]);
            AddChannel(db, rig.Host.AdminId, 2, now, [target]);
            db.ChannelPrograms.AddRange(
                Program(channel.Id, source, m.VersionB, now.AddHours(-2), now.AddHours(-1), entries[0].Id),
                Program(channel.Id, source, m.VersionB, now.AddHours(1), now.AddHours(2), entries[0].Id),
                Program(channel.Id, target, m.VersionA, now.AddHours(2), now.AddHours(3), entries[1].Id));
            db.ClipTags.AddRange(
                new ClipTag { ItemId = source, Tag = "intro", Source = ClipTagSource.Folder },
                new ClipTag { ItemId = source, Tag = "night", Source = ClipTagSource.Folder },
                new ClipTag { ItemId = target, Tag = "night", Source = ClipTagSource.Manual },
                new ClipTag { ItemId = target, Tag = "outro", Source = ClipTagSource.Manual });
            await db.SaveChangesAsync(Ct);
            channelId = channel.Id;
        }

        var participants = rig.Services.GetServices<IItemMergeParticipant>().ToList();
        var merge = new ItemMerge(m.LibraryId, [new ItemMergePair(source, target)], []);
        await using (var db = await rig.Host.ContextAsync())
        {
            var keys = await participants.Single(p => p.Module == "livetv").LockKeysAsync(db, merge, Ct);
            Assert.Equal([JobLockKeys.Channel(channelId)], keys);
            await using var transaction = await db.Database.BeginTransactionAsync(Ct);
            foreach (var participant in participants)
            {
                Assert.Null(await participant.CheckAsync(db, merge, Ct));
                await participant.ApplyAsync(db, merge, Ct);
            }
            await db.SaveChangesAsync(Ct);
            await db.MediaVersions.Where(v => v.ItemId == source).ExecuteUpdateAsync(u => u.SetProperty(v => v.ItemId, target), Ct);
            await db.Items.Where(i => i.Id == source).ExecuteDeleteAsync(Ct);
            await transaction.CommitAsync(Ct);
        }

        await using var check = await rig.Host.ContextAsync();
        Assert.Equal(3, await check.ScheduleEntries.CountAsync(e => e.SourceItemId == target, Ct));
        var programs = await check.ChannelPrograms.OrderBy(p => p.StartsAt).ToListAsync(Ct);
        Assert.Equal([target, target, target], programs.Select(p => p.ItemId));
        Assert.Equal([m.VersionB, m.VersionB, m.VersionA], programs.Select(p => p.MediaVersionId));
        var tags = await check.ClipTags.OrderBy(t => t.Tag).Select(t => new { t.ItemId, t.Tag, t.Source }).ToListAsync(Ct);
        Assert.Equal(
            [("intro", ClipTagSource.Folder), ("night", ClipTagSource.Manual), ("outro", ClipTagSource.Manual)],
            tags.Select(t => (t.Tag, t.Source)));
        Assert.All(tags, t => Assert.Equal(target, t.ItemId));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Deleting_a_user_removes_their_channels_revokes_channel_sessions_and_hands_shared_presets_over(DatabaseKind kind)
    {
        await using var rig = await Rig.StartAsync(kind, postgres);
        var m = await AddMoviesAsync(rig, removeA: false);
        var now = rig.Now;
        var leaving = await rig.Host.AddUserAsync();
        var early = await rig.Host.AddUserAsync();
        var tied = await rig.Host.AddUserAsync();
        var late = await rig.Host.AddUserAsync();
        Guid own, otherChannel, sessionId, privatePreset, sharedPreset;
        await using (var db = await rig.Host.ContextAsync())
        {
            var device = await AddDeviceAsync(db, late, now);
            var mine = AddChannel(db, leaving, 1, now, [m.A.Id]);
            db.ChannelPrograms.Add(Program(mine.Channel.Id, m.A.Id, m.VersionA, now.AddMinutes(-30), now.AddMinutes(30), mine.Entries[0].Id));
            db.ChannelLibraries.Add(new ChannelLibrary { ChannelId = mine.Channel.Id, LibraryId = m.LibraryId });
            db.ChannelMembers.Add(new ChannelMember { ChannelId = mine.Channel.Id, UserId = late });
            var lateChannel = AddChannel(db, late, 2, now.AddDays(-1), [m.B.Id]);
            // Same creation time: the smaller channel id wins.
            var tiedChannel = AddChannel(db, tied, 4, now.AddDays(-2), id: Guid.Parse("00000000-0000-7000-8000-000000000002"));
            var earlyChannel = AddChannel(db, early, 3, now.AddDays(-2), id: Guid.Parse("00000000-0000-7000-8000-000000000001"));
            db.ChannelMembers.Add(new ChannelMember { ChannelId = lateChannel.Channel.Id, UserId = leaving });
            var onlyMine = new FillerPreset { OwnerUserId = leaving, Name = "Mine", Role = FillerRole.Ident, CreatedAt = now, UpdatedAt = now };
            var shared = new FillerPreset { OwnerUserId = leaving, Name = "Shared", Role = FillerRole.Fallback, CreatedAt = now, UpdatedAt = now };
            db.FillerPresets.AddRange(onlyMine, shared);
            db.ChannelFillers.AddRange(
                new ChannelFiller { ChannelId = mine.Channel.Id, Role = FillerRole.Ident, FillerPresetId = onlyMine.Id },
                new ChannelFiller { ChannelId = mine.Channel.Id, Role = FillerRole.Fallback, FillerPresetId = shared.Id },
                new ChannelFiller { ChannelId = lateChannel.Channel.Id, Role = FillerRole.Fallback, FillerPresetId = shared.Id },
                new ChannelFiller { ChannelId = tiedChannel.Channel.Id, Role = FillerRole.Fallback, FillerPresetId = shared.Id },
                new ChannelFiller { ChannelId = earlyChannel.Channel.Id, Role = FillerRole.Fallback, FillerPresetId = shared.Id });
            var session = OpenSession(late, device, m.A.Id, m.VersionA, now, mine.Channel.Id);
            db.PlaybackSessions.Add(session);
            db.ChannelAudioPins.AddRange(Pin(mine.Channel.Id, m.A.Id, 1, now), Pin(lateChannel.Channel.Id, m.B.Id, 2, now));
            await db.SaveChangesAsync(Ct);
            (own, otherChannel, sessionId, privatePreset, sharedPreset) = (mine.Channel.Id, lateChannel.Channel.Id, session.Id, onlyMine.Id, shared.Id);
        }
        await rig.RestartAsync();

        Assert.Equal(HttpStatusCode.NoContent, (await rig.Host.SendAsync(HttpMethod.Delete, $"/users/{leaving}?purgeHistory=false")).StatusCode);

        var liveness = await rig.Services.GetRequiredService<ISessionRegistry>().CheckAsync(sessionId, Ct);
        Assert.Equal((SessionLivenessState.Ended, (SessionEndReason?)SessionEndReason.Revoked), (liveness.State, liveness.EndReason));
        await using var check = await rig.Host.ContextAsync();
        Assert.False(await check.Channels.AnyAsync(c => c.Id == own, Ct));
        Assert.False(await check.ScheduleBlocks.AnyAsync(b => b.ChannelId == own, Ct));
        Assert.Equal(1, await check.ScheduleEntries.CountAsync(Ct));
        Assert.Equal(1, await check.SourcePositions.CountAsync(Ct));
        Assert.False(await check.ChannelPrograms.AnyAsync(Ct));
        Assert.False(await check.ChannelLibraries.AnyAsync(Ct));
        Assert.False(await check.ChannelMembers.AnyAsync(Ct));
        Assert.False(await check.FillerPresets.AnyAsync(p => p.Id == privatePreset, Ct));
        var moved = await check.FillerPresets.SingleAsync(p => p.Id == sharedPreset, Ct);
        Assert.Equal((early, 1L, now), (moved.OwnerUserId, moved.Version, moved.UpdatedAt));
        Assert.Equal(3, await check.ChannelFillers.CountAsync(f => f.FillerPresetId == sharedPreset, Ct));
        Assert.True(await check.Channels.AnyAsync(c => c.Id == otherChannel, Ct));
        var ended = await check.PlaybackSessions.SingleAsync(s => s.Id == sessionId, Ct);
        Assert.Equal((null, (SessionEndReason?)SessionEndReason.Revoked, (DateTimeOffset?)now), (ended.ChannelId, ended.EndReason, ended.EndedAt));
        var pin = Assert.Single(await check.ChannelAudioPins.ToListAsync(Ct));
        Assert.Equal((otherChannel, m.B.Id, 2), (pin.ChannelId, pin.ItemId, pin.StreamIndex));
    }

    private static ChannelAudioPin Pin(Guid channelId, Guid itemId, int streamIndex, DateTimeOffset now, string? language = "ger", string? title = null) => new()
    {
        ChannelId = channelId, ItemId = itemId, StreamIndex = streamIndex, Language = language, Title = title, Channels = 2, CreatedAt = now,
        UpdatedAt = now,
    };

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Item_purge_removes_the_pins_of_the_item_and_locks_a_channel_that_only_pins_it_without_a_rebuild(DatabaseKind kind)
    {
        await using var rig = await Rig.StartAsync(kind, postgres);
        var m = await AddMoviesAsync(rig);
        var now = rig.Now;
        Guid pinOnly, other;
        await using (var db = await rig.Host.ContextAsync())
        {
            pinOnly = AddChannel(db, rig.Host.AdminId, 1, now).Channel.Id;
            other = AddChannel(db, rig.Host.AdminId, 2, now).Channel.Id;
            db.ChannelAudioPins.AddRange(Pin(pinOnly, m.A.Id, 1, now), Pin(other, m.B.Id, 2, now));
            await db.SaveChangesAsync(Ct);
        }

        await using (var db = await rig.Host.ContextAsync())
        {
            var livetv = rig.Services.GetServices<IItemPurgeParticipant>().Single(p => p.Module == "livetv");
            var keys = await livetv.LockKeysAsync(db, PurgeReason.ItemPurge, m.LibraryId, Ct);
            Assert.Equal(new[] { pinOnly, other }.Select(JobLockKeys.Channel).Order(StringComparer.Ordinal), keys.Order(StringComparer.Ordinal));
        }
        var result = await Purger(rig).PurgeItemAsync(m.A.Id, rig.Host.AdminId, Ct);

        Assert.True(result.Succeeded, result.Refusal?.Code);
        Assert.Equal(1, result.Counters["livetv.audioPins"]);
        Assert.False(result.Counters.ContainsKey("livetv.channels"));
        Assert.Empty(rig.Requests.All);
        await using var check = await rig.Host.ContextAsync();
        var pin = Assert.Single(await check.ChannelAudioPins.ToListAsync(Ct));
        Assert.Equal((other, m.B.Id), (pin.ChannelId, pin.ItemId));
        Assert.Equal(new[] { pinOnly, other }.Order(), (await check.Channels.Select(c => c.Id).ToListAsync(Ct)).Order());
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Merge_repoints_a_pin_drops_the_source_pin_where_the_target_is_pinned_and_locks_pin_only_channels(DatabaseKind kind)
    {
        await using var rig = await Rig.StartAsync(kind, postgres);
        var m = await AddMoviesAsync(rig, removeA: false);
        var now = rig.Now;
        var (target, source) = (m.A.Id, m.B.Id);
        Guid moving, conflicting, untouched;
        await using (var db = await rig.Host.ContextAsync())
        {
            moving = AddChannel(db, rig.Host.AdminId, 1, now).Channel.Id;
            conflicting = AddChannel(db, rig.Host.AdminId, 2, now).Channel.Id;
            untouched = AddChannel(db, rig.Host.AdminId, 3, now).Channel.Id;
            db.ChannelAudioPins.AddRange(
                Pin(moving, source, 3, now, title: "Comedy"),
                Pin(conflicting, source, 3, now, title: "Comedy"),
                Pin(conflicting, target, 1, now, language: "eng"),
                Pin(untouched, target, 2, now));
            await db.SaveChangesAsync(Ct);
        }

        var participants = rig.Services.GetServices<IItemMergeParticipant>().ToList();
        var merge = new ItemMerge(m.LibraryId, [new ItemMergePair(source, target)], []);
        PurgeCounters livetvCounters;
        await using (var db = await rig.Host.ContextAsync())
        {
            var livetv = participants.Single(p => p.Module == "livetv");
            var keys = await livetv.LockKeysAsync(db, merge, Ct);
            Assert.Equal(new[] { moving, conflicting }.Select(JobLockKeys.Channel).Order(StringComparer.Ordinal), keys.Order(StringComparer.Ordinal));
            await using var transaction = await db.Database.BeginTransactionAsync(Ct);
            livetvCounters = await livetv.ApplyAsync(db, merge, Ct);
            foreach (var participant in participants.Where(p => p != livetv))
                await participant.ApplyAsync(db, merge, Ct);
            await db.SaveChangesAsync(Ct);
            await db.MediaVersions.Where(v => v.ItemId == source).ExecuteUpdateAsync(u => u.SetProperty(v => v.ItemId, target), Ct);
            await db.Items.Where(i => i.Id == source).ExecuteDeleteAsync(Ct);
            await transaction.CommitAsync(Ct);
        }

        Assert.Equal(1, livetvCounters["livetv.audioPins"]);
        await using var check = await rig.Host.ContextAsync();
        var pins = (await check.ChannelAudioPins.ToListAsync(Ct)).OrderBy(p => p.StreamIndex).ThenBy(p => p.ChannelId)
            .Select(p => (p.ChannelId, p.ItemId, p.StreamIndex, p.Language, p.Title)).ToList();
        Assert.Equal(
            new[]
            {
                (conflicting, target, 1, (string?)"eng", (string?)null),
                (untouched, target, 2, (string?)"ger", (string?)null),
                (moving, target, 3, (string?)"ger", (string?)"Comedy"),
            },
            pins);
    }
}
