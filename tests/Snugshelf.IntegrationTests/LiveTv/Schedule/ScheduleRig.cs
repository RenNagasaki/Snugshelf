using System.Collections.Concurrent;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Snugshelf.Core.Configuration;
using Snugshelf.Core.Data;
using Snugshelf.Core.Entities;
using Snugshelf.Core.Events;
using Snugshelf.Core.Items;
using Snugshelf.Core.Jobs;
using Snugshelf.Core.LiveTv;
using Snugshelf.Data;
using Snugshelf.IntegrationTests.Database;
using Snugshelf.IntegrationTests.Metadata;
using Snugshelf.IntegrationTests.Postgres;
using Snugshelf.LibraryTypes.Video;
using Snugshelf.Streaming.LiveTv.Schedule;

namespace Snugshelf.IntegrationTests.LiveTv.Schedule;

/// <summary>A clock the test sets freely, also backwards (a one-shot build after an incremental one); timers run in real time.</summary>
internal sealed class ManualClock(DateTimeOffset now) : TimeProvider
{
    public DateTimeOffset Now { get; set; } = now;

    public override DateTimeOffset GetUtcNow() => Now;
}

/// <summary>A materialized program as the determinism criterion compares it (UTC, no row id).</summary>
internal sealed record ProgramRow(DateTimeOffset StartsAt, DateTimeOffset EndsAt, Guid? ItemId, Guid? VersionId, long InTicks, long OutTicks,
    ProgramRole Role, Guid? EntryId, long GroupId, string Title)
{
    public static ProgramRow Of(ChannelProgram p) => new(new DateTimeOffset(p.StartsAt.UtcTicks, TimeSpan.Zero),
        new DateTimeOffset(p.EndsAt.UtcTicks, TimeSpan.Zero), p.ItemId, p.MediaVersionId, p.InPointTicks, p.OutPointTicks, p.Role, p.EntryId,
        p.GroupId, p.Title);
}

/// <summary>
/// Host for the job, determinism and ticker tests of plan <c>m6-schedule</c> T7: a <see cref="ManualClock"/>, recorded
/// schedule requests (the API and the triggers never start jobs on their own) and recorded <c>channel</c> events; the
/// builder and the real <c>channel-schedule</c> handler run on demand.
/// </summary>
internal sealed class ScheduleRig : IAsyncDisposable
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private ScheduleRig(ItemHost host, ManualClock clock, LiveTvApiRig.RecordingRequests requests)
    {
        Host = host;
        Clock = clock;
        Requests = requests;
        Service<IEventBus>().Subscribe<ChannelClientEvent>(Events.Enqueue);
    }

    public ItemHost Host { get; }

    public ManualClock Clock { get; }

    public LiveTvApiRig.RecordingRequests Requests { get; }

    public ConcurrentQueue<ChannelClientEvent> Events { get; } = new();

    public Guid AdminId => Host.AdminId;

    public ItemViewer Admin => ItemViewer.Admin(AdminId);

    public ChannelScheduleBuilder Builder => Service<ChannelScheduleBuilder>();

    public static async Task<ScheduleRig> StartAsync(DatabaseKind kind, PostgresFixture postgres, DateTimeOffset now,
        Action<IServiceCollection>? services = null)
    {
        var clock = new ManualClock(now);
        var requests = new LiveTvApiRig.RecordingRequests();
        var host = await ItemHost.StartAsync(kind, postgres, s =>
        {
            s.AddSingleton<TimeProvider>(clock);
            s.AddSingleton<IChannelScheduleRequests>(requests);
            services?.Invoke(s);
        });
        return new ScheduleRig(host, clock, requests);
    }

    public T Service<T>() where T : notnull => Host.Host.Services.GetRequiredService<T>();

    public int HorizonHours
    {
        set => Service<SnugshelfSettings>().LiveTv.HorizonHours = value;
    }

    public Task<ChannelScheduleOutcome> RunAsync(Guid channelId, ChannelScheduleOperation operation = ChannelScheduleOperation.Extend,
        DateTimeOffset? at = null) => Builder.RunAsync(channelId, operation, at, Ct);

    /// <summary>One run through the scheduler and the real handler; returns the finished job row.</summary>
    public async Task<Job> RunJobAsync(Guid channelId, ChannelScheduleOperation operation = ChannelScheduleOperation.Extend, DateTimeOffset? at = null)
    {
        var queued = await Service<IJobScheduler>().EnqueueAsync(ChannelScheduleJobParameters.For(new ChannelScheduleRequest(channelId, operation, at)), Ct);
        return await Host.WaitForJobAsync(queued.JobId);
    }

    public async Task<List<ChannelProgram>> ProgramsAsync(Guid channelId)
    {
        await using var db = await Host.ContextAsync();
        var rows = await db.ChannelPrograms.AsNoTracking().Where(p => p.ChannelId == channelId).ToListAsync(Ct);
        return [.. rows.OrderBy(p => p.StartsAt)];
    }

    public async Task<List<ProgramRow>> RowsAsync(Guid channelId) => [.. (await ProgramsAsync(channelId)).Select(ProgramRow.Of)];

    public async Task<Dictionary<Guid, SourcePosition>> PositionsAsync(Guid channelId)
    {
        await using var db = await Host.ContextAsync();
        return await db.SourcePositions.AsNoTracking()
            .Where(p => db.ScheduleEntries.Any(e => e.Id == p.EntryId && db.ScheduleBlocks.Any(b => b.Id == e.BlockId && b.ChannelId == channelId)))
            .ToDictionaryAsync(p => p.EntryId, Ct);
    }

    /// <summary>Removes every program and position of the channel, as if it had never been built.</summary>
    public async Task ClearAsync(Guid channelId)
    {
        await using var db = await Host.ContextAsync();
        await db.ChannelPrograms.Where(p => p.ChannelId == channelId).ExecuteDeleteAsync(Ct);
        await db.SourcePositions
            .Where(p => db.ScheduleEntries.Any(e => e.Id == p.EntryId && db.ScheduleBlocks.Any(b => b.Id == e.BlockId && b.ChannelId == channelId)))
            .ExecuteDeleteAsync(Ct);
    }

    public async Task SaveAsync(ScheduleScene scene)
    {
        await using var db = await Host.ContextAsync();
        await scene.SaveAsync(db);
    }

    /// <summary>A user with a rating limit and access to <paramref name="libraries"/>.</summary>
    public async Task<Guid> UserAsync(int? maxAge = null, params Guid[] libraries)
    {
        var id = await Host.AddUserAsync();
        await using var db = await Host.ContextAsync();
        await db.Users.Where(u => u.Id == id).ExecuteUpdateAsync(u => u.SetProperty(x => x.MaxAge, maxAge), Ct);
        db.UserLibraryAccess.AddRange(libraries.Select(l => new UserLibraryAccess { UserId = id, LibraryId = l }));
        await db.SaveChangesAsync(Ct);
        Service<IItemVisibilityCache>().InvalidateUser(id);
        return id;
    }

    public ValueTask DisposeAsync() => Host.DisposeAsync();
}

/// <summary>
/// Rows of a scheduling scene inserted directly: items through <see cref="ScheduleSeed"/> (created long before every test
/// clock, so every item belongs to the first round), clips with tags and exact lengths, a channel with blocks, entries,
/// presets and fillers. <see cref="SaveAsync"/> writes the seed first, then the schedule rows.
/// </summary>
internal sealed class ScheduleScene
{
    public static readonly DateTimeOffset Early = new(2025, 1, 1, 0, 0, 0, TimeSpan.Zero);

    private static int _numbers;

    private readonly List<object> _rows = [];
    private readonly Dictionary<Guid, int> _entryCounts = [];
    private int _counter;

    public ScheduleSeed Seed { get; } = new();

    public Library Library(string type) => Seed.Library(type);

    public Item Movie(Library library, string title, double minutes, int? rating = null, params double[] chapterMinutes)
    {
        var item = Seed.Item(library, VideoKinds.Movie, title, rating: rating, createdAt: Early);
        Seed.Version(item, Ms(minutes), chaptersMs: [.. chapterMinutes.Select(Ms)]);
        return item;
    }

    public Item Show(Library library, string title) => Seed.Item(library, VideoKinds.Show, title, createdAt: Early);

    public Item Season(Library library, Item show, int number) =>
        Seed.Item(library, VideoKinds.Season, $"Season {number}", show, number, createdAt: Early);

    public Item Episode(Library library, Item season, int number, double minutes, int? rating = null, params double[] chapterMinutes)
    {
        var item = Seed.Item(library, VideoKinds.Episode, $"Episode {number}", season, number, rating, createdAt: Early);
        Seed.Version(item, Ms(minutes), chaptersMs: [.. chapterMinutes.Select(Ms)]);
        return item;
    }

    /// <summary>A clip of exactly <paramref name="milliseconds"/> with its tags.</summary>
    public Item Clip(Library library, string title, long milliseconds, int? rating, params string[] tags)
    {
        var clip = Seed.Item(library, VideoKinds.Clip, title, rating: rating, createdAt: Early);
        Seed.Version(clip, milliseconds);
        foreach (var tag in tags)
            _rows.Add(new ClipTag { ItemId = clip.Id, Tag = tag, Source = ClipTagSource.Manual });
        return clip;
    }

    public Playlist Playlist(Guid userId, params Item[] items) => Seed.Playlist(userId, items);

    public Channel Channel(Guid ownerId, DateTimeOffset epoch, string timeZone = "UTC", int? roundStartMinutes = null, long seed = 42)
    {
        var number = Interlocked.Increment(ref _numbers);
        var channel = new Channel
        {
            Number = number, Name = $"Channel {number}", OwnerUserId = ownerId, Visibility = ChannelVisibility.AllUsers,
            Playback = ChannelPlayback.Default, Seed = seed, Epoch = epoch, TimeZone = timeZone, RoundStartMinutes = roundStartMinutes,
            ProfileKey = "1080p", CreatedAt = epoch, UpdatedAt = epoch, RatingStale = true, Version = 1, ScheduleVersion = 1,
        };
        _rows.Add(channel);
        return channel;
    }

    public ScheduleBlock Block(Channel channel, WeekDays days, int hour, int minute = 0)
    {
        var block = new ScheduleBlock
        {
            ChannelId = channel.Id, Index = _rows.OfType<ScheduleBlock>().Count(b => b.ChannelId == channel.Id), Days = days,
            StartLocal = new TimeOnly(hour, minute),
        };
        _rows.Add(block);
        return block;
    }

    public ScheduleEntry Entry(ScheduleBlock block, ScheduleSourceKind kind, Guid sourceId, ScheduleOrder order = ScheduleOrder.Chronological,
        SchedulePlayMode mode = SchedulePlayMode.One, int? count = null, int? durationMinutes = null, TimeOnly? fixedStart = null,
        int? minRepeatDistance = null, string? customTitle = null)
    {
        var index = _entryCounts.GetValueOrDefault(block.Id);
        _entryCounts[block.Id] = index + 1;
        var entry = new ScheduleEntry
        {
            BlockId = block.Id, Index = index, SourceKind = kind, Order = order, PlayMode = mode, Count = count, DurationMinutes = durationMinutes,
            FixedStartLocal = fixedStart, MinRepeatDistance = minRepeatDistance, CustomTitle = customTitle,
            SourceItemId = kind == ScheduleSourceKind.Playlist ? null : sourceId,
            SourcePlaylistId = kind == ScheduleSourceKind.Playlist ? sourceId : null,
        };
        _rows.Add(entry);
        return entry;
    }

    public FillerPreset Preset(Guid ownerId, FillerRole role, string tag, FillerCondition condition = FillerCondition.Always, int clipCount = 1,
        FillerOrder order = FillerOrder.Chronological, MidRollMode? midRollMode = null, int? intervalMinutes = null, int minSpacingMinutes = 8)
    {
        var preset = new FillerPreset
        {
            OwnerUserId = ownerId, Name = $"{role} {++_counter}", Role = role, Condition = condition, ClipCount = clipCount, Order = order,
            MidRollMode = midRollMode, IntervalMinutes = intervalMinutes, MinSpacingMinutes = minSpacingMinutes, ClipTag = tag,
            CreatedAt = Early, UpdatedAt = Early, Version = 1,
        };
        _rows.Add(preset);
        return preset;
    }

    public void Filler(Channel channel, FillerPreset preset, ScheduleBlock? block = null) =>
        _rows.Add(new ChannelFiller { ChannelId = channel.Id, Role = preset.Role, FillerPresetId = preset.Id, BlockId = block?.Id });

    public async Task SaveAsync(SnugshelfDbContext db)
    {
        await Seed.SaveAsync(db);
        db.AddRange(_rows);
        await db.SaveChangesAsync(TestContext.Current.CancellationToken);
        _rows.Clear();
    }

    public static long Ms(double minutes) => (long)Math.Round(minutes * 60_000);

    public const WeekDays EveryDay = WeekDays.Monday | WeekDays.Tuesday | WeekDays.Wednesday | WeekDays.Thursday | WeekDays.Friday
        | WeekDays.Saturday | WeekDays.Sunday;

    public const WeekDays Weekdays = WeekDays.Monday | WeekDays.Tuesday | WeekDays.Wednesday | WeekDays.Thursday | WeekDays.Friday;

    public const WeekDays MondayToSaturday = Weekdays | WeekDays.Saturday;
}

/// <summary>Checks shared by the T7 classes.</summary>
internal static class Timeline
{
    /// <summary>No hole, no overlap, positive lengths, whole milliseconds, from <paramref name="start"/> to at least <paramref name="until"/>.</summary>
    public static void AssertContiguous(IReadOnlyList<ProgramRow> rows, DateTimeOffset start, DateTimeOffset until)
    {
        Assert.NotEmpty(rows);
        Assert.Equal(start, rows[0].StartsAt);
        for (var i = 0; i < rows.Count; i++)
        {
            var row = rows[i];
            Assert.True(row.EndsAt > row.StartsAt, $"program {i} ({row}) has a positive length");
            Assert.Equal(0, row.StartsAt.UtcTicks % TimeSpan.TicksPerMillisecond);
            Assert.Equal(0, row.EndsAt.UtcTicks % TimeSpan.TicksPerMillisecond);
            if (i > 0)
                Assert.True(rows[i - 1].EndsAt == row.StartsAt, $"program {i} ({row}) starts where program {i - 1} ({rows[i - 1]}) ends");
        }
        Assert.True(rows[^1].EndsAt >= until, $"the timeline reaches {until:O}, ends {rows[^1].EndsAt:O}");
    }

    /// <summary>Equal lists; on a difference the message names the first differing program.</summary>
    public static void AssertSame(IReadOnlyList<ProgramRow> expected, IReadOnlyList<ProgramRow> actual, string what)
    {
        var count = Math.Min(expected.Count, actual.Count);
        for (var i = 0; i < count; i++)
        {
            if (expected[i] != actual[i])
                Assert.Fail($"{what}: program {i} differs\nexpected {expected[i]}\nactual   {actual[i]}");
        }
        Assert.True(expected.Count == actual.Count, $"{what}: {expected.Count} programs expected, {actual.Count} found");
    }

    /// <summary>The first content program of every group, in time order.</summary>
    public static List<ProgramRow> ContentStarts(IEnumerable<ProgramRow> rows) =>
        [.. rows.Where(r => r.Role == ProgramRole.Content).GroupBy(r => r.GroupId).Select(g => g.MinBy(r => r.StartsAt)!).OrderBy(r => r.StartsAt)];
}
