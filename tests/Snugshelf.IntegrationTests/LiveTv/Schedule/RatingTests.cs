using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Snugshelf.Core.Data;
using Snugshelf.Core.Entities;
using Snugshelf.Core.Items;
using Snugshelf.Core.Items.Kinds;
using Snugshelf.Core.Libraries;
using Snugshelf.Data;
using Snugshelf.IntegrationTests.Database;
using Snugshelf.IntegrationTests.Metadata;
using Snugshelf.IntegrationTests.Postgres;
using Snugshelf.LibraryTypes.Video;
using Snugshelf.Streaming.LiveTv.Schedule;
using Snugshelf.Streaming.LiveTv.Schedule.Engine;

namespace Snugshelf.IntegrationTests.LiveTv.Schedule;

/// <summary>
/// Rows of a Live TV scene inserted directly (libraries, items with a version and a file, clips with tags, channels with
/// entries and fillers), saved in one go. Shared by <see cref="RatingTests"/> and <see cref="TriggerTests"/>.
/// </summary>
internal sealed class ScheduleSeed
{
    public static readonly DateTimeOffset T0 = new(2026, 12, 1, 12, 0, 0, TimeSpan.Zero);

    private readonly List<object> _rows = [];
    private readonly Dictionary<Guid, ScheduleBlock> _blocks = [];
    private readonly Dictionary<Guid, MediaFile> _files = [];
    private int _counter;

    public Library Library(string type)
    {
        var library = new Library { Name = $"{type} {++_counter}", Type = type, CreatedAt = T0 };
        _rows.Add(library);
        return library;
    }

    public Item Item(Library library, ItemKind kind, string title, Item? parent = null, int? index = null, int? rating = null,
        DateTimeOffset? removedAt = null, DateTimeOffset? createdAt = null, int? seasonNumber = null)
    {
        var item = new Item
        {
            LibraryId = library.Id, ParentId = parent?.Id, Kind = kind, Title = title, SortTitle = title, IndexNumber = index,
            ParentIndexNumber = seasonNumber, AgeRating = rating, EffectiveAgeRating = rating, AddedAt = T0,
            AddedAtSource = AddedAtSource.Scan, CreatedAt = createdAt ?? T0, UpdatedAt = T0, RemovedAt = removedAt,
        };
        _rows.Add(item);
        return item;
    }

    /// <summary>A version with one file of <paramref name="runtimeMs"/>; <paramref name="missing"/> makes it unplayable.</summary>
    public MediaVersion Version(Item item, long runtimeMs = 1_800_000, bool missing = false, int? height = 1080, long[]? chaptersMs = null,
        DateTimeOffset? removedAt = null)
    {
        var version = new MediaVersion { ItemId = item.Id, Height = height, Runtime = TimeSpan.FromMilliseconds(runtimeMs), RemovedAt = removedAt };
        var file = new MediaFile
        {
            MediaVersionId = version.Id, Path = $"/media/{item.Id:N}/{++_counter}.mkv", MTime = T0, Size = 1,
            Runtime = TimeSpan.FromMilliseconds(runtimeMs), MissingSince = missing ? T0 : null,
        };
        _rows.Add(version);
        _rows.Add(file);
        _files[version.Id] = file;
        _rows.Add(new MediaStream { MediaFileId = file.Id, Index = 0, Type = MediaStreamType.Video, Codec = "h264" });
        var index = 0;
        foreach (var start in chaptersMs ?? [])
        {
            _rows.Add(new MediaChapter
            {
                MediaFileId = file.Id, Index = index++, StartTicks = start * TimeSpan.TicksPerMillisecond,
                EndTicks = (start + 1000) * TimeSpan.TicksPerMillisecond,
            });
        }
        return version;
    }

    /// <summary>An embedded audio stream in the file of <paramref name="version"/> (a version of <see cref="Version"/>).</summary>
    public MediaStream Audio(MediaVersion version, int index, string? language, string? title = null, int? channels = 2, bool isDefault = false,
        string codec = "aac")
    {
        var stream = new MediaStream
        {
            MediaFileId = _files[version.Id].Id, Index = index, Type = MediaStreamType.Audio, Codec = codec, Language = language, Title = title,
            Channels = channels, IsDefault = isDefault,
        };
        _rows.Add(stream);
        return stream;
    }

    /// <summary>Any other row, saved with the scene.</summary>
    public void Add(object row) => _rows.Add(row);

    /// <summary>An item with one playable 30-minute version.</summary>
    public Item Playable(Library library, ItemKind kind, string title, Item? parent = null, int? index = null, int? rating = null)
    {
        var item = Item(library, kind, title, parent, index, rating);
        Version(item);
        return item;
    }

    public Item Clip(Library library, string title, int? rating, params string[] tags)
    {
        var clip = Playable(library, VideoKinds.Clip, title, rating: rating);
        foreach (var tag in tags)
            _rows.Add(new ClipTag { ItemId = clip.Id, Tag = tag, Source = ClipTagSource.Manual });
        return clip;
    }

    public Channel Channel(Guid ownerId, int number, int? ageRating = null, bool hasUnrated = false)
    {
        var channel = new Channel
        {
            Number = number, Name = $"Channel {number}", OwnerUserId = ownerId, Visibility = ChannelVisibility.AllUsers,
            Playback = ChannelPlayback.Default, Seed = 42, Epoch = T0, TimeZone = "UTC", ProfileKey = "1080p", CreatedAt = T0,
            UpdatedAt = T0, AgeRating = ageRating, HasUnrated = hasUnrated, Version = 3, ScheduleVersion = 5,
        };
        _rows.Add(channel);
        return channel;
    }

    public ScheduleEntry Entry(Channel channel, ScheduleSourceKind kind, Guid? itemId = null, Guid? playlistId = null)
    {
        if (!_blocks.TryGetValue(channel.Id, out var block))
        {
            block = new ScheduleBlock { ChannelId = channel.Id, Index = 0, Days = WeekDays.Monday, StartLocal = new TimeOnly(6, 0) };
            _blocks[channel.Id] = block;
            _rows.Add(block);
        }
        var entry = new ScheduleEntry
        {
            BlockId = block.Id, Index = _counter++, SourceKind = kind, SourceItemId = itemId, SourcePlaylistId = playlistId,
            Order = ScheduleOrder.Chronological, PlayMode = SchedulePlayMode.One,
        };
        _rows.Add(entry);
        return entry;
    }

    public FillerPreset Preset(Guid ownerId, Guid? clipLibraryId, string? tag, params Channel[] usedBy)
    {
        var preset = new FillerPreset
        {
            OwnerUserId = ownerId, Name = $"Preset {++_counter}", Role = FillerRole.PreRoll, Condition = FillerCondition.Always,
            ClipLibraryId = clipLibraryId, ClipTag = tag, CreatedAt = T0, UpdatedAt = T0,
        };
        _rows.Add(preset);
        foreach (var channel in usedBy)
            _rows.Add(new ChannelFiller { ChannelId = channel.Id, Role = FillerRole.PreRoll, FillerPresetId = preset.Id });
        return preset;
    }

    public Playlist Playlist(Guid userId, params Item[] items)
    {
        var playlist = new Playlist { UserId = userId, Name = $"List {++_counter}", CreatedAt = T0, UpdatedAt = T0 };
        _rows.Add(playlist);
        var position = 10;
        foreach (var item in items)
        {
            _rows.Add(new PlaylistEntry { PlaylistId = playlist.Id, ItemId = item.Id, Position = position, AddedAt = T0 });
            position -= 3;
        }
        return playlist;
    }

    public async Task SaveAsync(SnugshelfDbContext db)
    {
        ArgumentNullException.ThrowIfNull(db);
        db.AddRange(_rows);
        await db.SaveChangesAsync(TestContext.Current.CancellationToken);
        _rows.Clear();
    }
}

/// <summary>
/// <see cref="ChannelRatingCalculator"/> (plan <c>m6-schedule</c> T4): eligibility and order of the sources for the
/// owner's view (BLK-3), the clip source (N-MAJ-1), the rating and <c>ChannelLibrary</c>, the write and the query budget.
/// Both providers.
/// </summary>
public sealed class RatingTests(PostgresFixture postgres)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static ItemViewer Admin => ItemViewer.Admin(Guid.CreateVersion7());

    private static async Task<Guid> AddOwnerAsync(ItemHost host, int? maxAge, UnratedPolicy policy, params Library[] access)
    {
        var id = await host.AddUserAsync();
        await using var db = await host.ContextAsync();
        await db.Users.Where(u => u.Id == id).ExecuteUpdateAsync(u => u.SetProperty(x => x.MaxAge, maxAge).SetProperty(x => x.UnratedPolicy, policy), Ct);
        db.UserLibraryAccess.AddRange(access.Select(l => new UserLibraryAccess { UserId = id, LibraryId = l.Id }));
        await db.SaveChangesAsync(Ct);
        return id;
    }

    private static ChannelRatingCalculator Calculator(ItemHost host) => host.Host.Services.GetRequiredService<ChannelRatingCalculator>();

    private static IItemKinds Kinds(ItemHost host) => host.Host.Services.GetRequiredService<IItemKinds>();

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Rating_is_the_maximum_over_eligible_items_and_clips_and_the_write_keeps_versions(DatabaseKind kind)
    {
        await using var host = await ItemHost.StartAsync(kind, postgres);
        var seed = new ScheduleSeed();
        var shows = seed.Library(LibraryTypeNames.Shows);
        var clips = seed.Library(LibraryTypeNames.Clips);
        var otherClips = seed.Library(LibraryTypeNames.Clips);
        var show = seed.Item(shows, VideoKinds.Show, "Show");
        var season = seed.Item(shows, VideoKinds.Season, "Season 1", show, 1);
        seed.Playable(shows, VideoKinds.Episode, "E1", season, 1, rating: 6);
        seed.Playable(shows, VideoKinds.Episode, "E2", season, 2, rating: 12);
        seed.Playable(shows, VideoKinds.Episode, "E3", season, 3);
        seed.Clip(clips, "Ad 1", 16, "ads");
        seed.Clip(otherClips, "Ad 2", 16, "ads");
        seed.Clip(clips, "Untagged", 18);
        var channel = seed.Channel(host.AdminId, 1);
        seed.Entry(channel, ScheduleSourceKind.Show, show.Id);
        seed.Preset(host.AdminId, null, "ads", channel);
        await using (var db = await host.ContextAsync())
        {
            await seed.SaveAsync(db);
            await db.Channels.Where(c => c.Id == channel.Id).ExecuteUpdateAsync(u => u.SetProperty(c => c.RatingStale, true), Ct);
        }

        await using var read = await host.ContextAsync();
        var rating = await Calculator(host).ComputeAsync(read, channel.Id, Ct);

        Assert.NotNull(rating);
        Assert.Equal(16, rating.AgeRating);
        Assert.True(rating.HasUnrated);
        Assert.Equal(new[] { new ChannelLibraryRef(shows.Id, false), new ChannelLibraryRef(clips.Id, true), new ChannelLibraryRef(otherClips.Id, true) }
            .OrderBy(l => l.LibraryId), rating.Libraries);

        Assert.True(await ChannelRatingCalculator.ApplyAsync(read, channel.Id, rating, Ct));
        await using var check = await host.ContextAsync();
        var stored = await check.Channels.AsNoTracking().SingleAsync(c => c.Id == channel.Id, Ct);
        Assert.Equal(16, stored.AgeRating);
        Assert.True(stored.HasUnrated);
        Assert.False(stored.RatingStale);
        Assert.Equal(3, stored.Version);
        Assert.Equal(5, stored.ScheduleVersion);
        Assert.Equal(ScheduleSeed.T0, stored.UpdatedAt);
        var libraries = await check.ChannelLibraries.AsNoTracking().Where(l => l.ChannelId == channel.Id)
            .Select(l => new ChannelLibraryRef(l.LibraryId, l.IsClipLibrary)).ToListAsync(Ct);
        Assert.Equal(rating.Libraries, libraries.OrderBy(l => l.LibraryId));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Apply_replaces_the_libraries_and_reports_a_missing_channel(DatabaseKind kind)
    {
        await using var host = await ItemHost.StartAsync(kind, postgres);
        var seed = new ScheduleSeed();
        var old = seed.Library(LibraryTypeNames.Movies);
        var movies = seed.Library(LibraryTypeNames.Movies);
        var channel = seed.Channel(host.AdminId, 1, 18, hasUnrated: true);
        await using var db = await host.ContextAsync();
        await seed.SaveAsync(db);
        db.ChannelLibraries.Add(new ChannelLibrary { ChannelId = channel.Id, LibraryId = old.Id });
        await db.SaveChangesAsync(Ct);

        var empty = new ChannelRating(null, false, [new ChannelLibraryRef(movies.Id, false)]);
        Assert.True(await ChannelRatingCalculator.ApplyAsync(db, channel.Id, empty, Ct));
        Assert.False(await ChannelRatingCalculator.ApplyAsync(db, Guid.CreateVersion7(), empty, Ct));

        await using var check = await host.ContextAsync();
        var stored = await check.Channels.AsNoTracking().SingleAsync(c => c.Id == channel.Id, Ct);
        Assert.Null(stored.AgeRating);
        Assert.False(stored.HasUnrated);
        Assert.Equal([movies.Id], await check.ChannelLibraries.Where(l => l.ChannelId == channel.Id).Select(l => l.LibraryId).ToListAsync(Ct));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Owner_with_max_age_12_gets_only_12_episodes_and_clips_without_library_access(DatabaseKind kind)
    {
        await using var host = await ItemHost.StartAsync(kind, postgres);
        var seed = new ScheduleSeed();
        var shows = seed.Library(LibraryTypeNames.Shows);
        var clips = seed.Library(LibraryTypeNames.Clips);
        var show = seed.Item(shows, VideoKinds.Show, "Show");
        var season = seed.Item(shows, VideoKinds.Season, "Season 1", show, 1);
        var e1 = seed.Playable(shows, VideoKinds.Episode, "E1", season, 1, rating: 12);
        seed.Playable(shows, VideoKinds.Episode, "E2", season, 2, rating: 16);
        var e3 = seed.Playable(shows, VideoKinds.Episode, "E3", season, 3, rating: 12);
        var allowed = seed.Clip(clips, "A", 12, "ads");
        seed.Clip(clips, "B", 18, "ads");
        var unrated = seed.Clip(clips, "C", null, "ads");
        await using (var db = await host.ContextAsync())
            await seed.SaveAsync(db);
        var ownerId = await AddOwnerAsync(host, 12, UnratedPolicy.Show, shows);
        var channel = seed.Channel(ownerId, 1);
        var entry = seed.Entry(channel, ScheduleSourceKind.Show, show.Id);
        seed.Preset(ownerId, clips.Id, "ads", channel);
        await using (var db = await host.ContextAsync())
            await seed.SaveAsync(db);
        var owner = await host.Host.Services.GetRequiredService<IItemVisibilityCache>().GetViewerAsync(ownerId, Ct);
        Assert.NotNull(owner);
        Assert.DoesNotContain(clips.Id, owner.LibraryIds);

        await using var read = await host.ContextAsync();
        var sources = await ChannelRatingCalculator.SourceItemsAsync(read, Kinds(host), owner, [entry], Ct);
        var presets = await read.FillerPresets.AsNoTracking().ToListAsync(Ct);
        var picked = await ChannelRatingCalculator.ClipsAsync(read, Kinds(host), owner, presets, Ct);
        var rating = await Calculator(host).ComputeAsync(read, channel.Id, Ct);

        Assert.Equal([e1.Id, e3.Id], sources.ByEntry[entry.Id].Select(s => s.ItemId));
        Assert.Equal(1, sources.Skipped);
        Assert.Equal([allowed.Id, unrated.Id], picked.ByPreset[presets[0].Id].Select(c => c.ItemId));
        Assert.Equal(12, rating!.AgeRating);
        Assert.True(rating.HasUnrated);
        Assert.Equal(new[] { new ChannelLibraryRef(shows.Id, false), new ChannelLibraryRef(clips.Id, true) }.OrderBy(l => l.LibraryId), rating.Libraries);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Unrated_clip_is_not_eligible_for_an_owner_who_hides_unrated(DatabaseKind kind)
    {
        await using var host = await ItemHost.StartAsync(kind, postgres);
        var seed = new ScheduleSeed();
        var clips = seed.Library(LibraryTypeNames.Clips);
        var rated = seed.Clip(clips, "Rated", 6, "ads");
        seed.Clip(clips, "Unrated", null, "ads");
        await using var db = await host.ContextAsync();
        await seed.SaveAsync(db);
        var preset = seed.Preset(host.AdminId, null, "ads");
        await seed.SaveAsync(db);
        var owner = new ItemViewer(Guid.CreateVersion7(), false, new HashSet<Guid>(), 16, UnratedPolicy.Hide);

        var picked = await ChannelRatingCalculator.ClipsAsync(db, Kinds(host), owner, [preset], Ct);

        Assert.Equal([rated.Id], picked.ByPreset[preset.Id].Select(c => c.ItemId));
        Assert.Equal([new RatedItem(rated.Id, clips.Id, 6)], picked.Eligible);
        var rating = ChannelRatingCalculator.Rate(ChannelSources.Empty, picked);
        Assert.Equal(6, rating.AgeRating);
        Assert.False(rating.HasUnrated);
        Assert.Equal([new ChannelLibraryRef(clips.Id, true)], rating.Libraries);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Admin_owner_gets_every_episode_and_clip(DatabaseKind kind)
    {
        await using var host = await ItemHost.StartAsync(kind, postgres);
        var seed = new ScheduleSeed();
        var shows = seed.Library(LibraryTypeNames.Shows);
        var clips = seed.Library(LibraryTypeNames.Clips);
        var show = seed.Item(shows, VideoKinds.Show, "Show");
        var season = seed.Item(shows, VideoKinds.Season, "Season 1", show, 1);
        var e1 = seed.Playable(shows, VideoKinds.Episode, "E1", season, 1, rating: 12);
        var e2 = seed.Playable(shows, VideoKinds.Episode, "E2", season, 2, rating: 16);
        seed.Clip(clips, "B", 18, "ads");
        seed.Clip(clips, "A", null, "ads");
        var channel = seed.Channel(host.AdminId, 1);
        seed.Entry(channel, ScheduleSourceKind.Show, show.Id);
        seed.Preset(host.AdminId, null, "ads", channel);
        await using var db = await host.ContextAsync();
        await seed.SaveAsync(db);

        var rating = await Calculator(host).ComputeAsync(db, channel.Id, Ct);
        var sources = await ChannelRatingCalculator.SourceItemsAsync(db, Kinds(host), Admin, await db.ScheduleEntries.AsNoTracking().ToListAsync(Ct), Ct);

        Assert.Equal([e1.Id, e2.Id], sources.ByEntry.Values.Single().Select(s => s.ItemId));
        Assert.Equal(0, sources.Skipped);
        Assert.Equal(18, rating!.AgeRating);
        Assert.True(rating.HasUnrated);
        Assert.Null(await Calculator(host).ComputeAsync(db, Guid.CreateVersion7(), Ct));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Sources_come_in_source_order_with_the_values_the_engine_needs(DatabaseKind kind)
    {
        await using var host = await ItemHost.StartAsync(kind, postgres);
        var seed = new ScheduleSeed();
        var shows = seed.Library(LibraryTypeNames.Shows);
        var movies = seed.Library(LibraryTypeNames.Movies);
        var show = seed.Item(shows, VideoKinds.Show, "The Show");
        var specials = seed.Item(shows, VideoKinds.Season, "Specials", show, 0);
        var s2 = seed.Item(shows, VideoKinds.Season, "Season 2", show, 2);
        var s1 = seed.Item(shows, VideoKinds.Season, "Season 1", show, 1);
        var special = seed.Playable(shows, VideoKinds.Episode, "Special", specials, 1);
        var s2e1 = seed.Playable(shows, VideoKinds.Episode, "S2E1", s2, 1);
        var s1e2 = seed.Playable(shows, VideoKinds.Episode, "S1E2", s1, 2);
        var s1e1 = seed.Item(shows, VideoKinds.Episode, "S1E1", s1, 1, rating: 12, createdAt: ScheduleSeed.T0.AddDays(1));
        var s1e1Version = seed.Version(s1e1, runtimeMs: 1_234_567, chaptersMs: [0, 300_000, 600_500]);
        seed.Version(s1e1, runtimeMs: 1_000_000, height: 720);
        var movie = seed.Playable(movies, VideoKinds.Movie, "Movie");
        var channel = seed.Channel(host.AdminId, 1);
        var byShow = seed.Entry(channel, ScheduleSourceKind.Show, show.Id);
        var bySeason = seed.Entry(channel, ScheduleSourceKind.Season, s1.Id);
        var byEpisode = seed.Entry(channel, ScheduleSourceKind.Episode, s1e1.Id);
        var byMovie = seed.Entry(channel, ScheduleSourceKind.Movie, movie.Id);
        var playlist = seed.Playlist(host.AdminId, movie, s2e1, s1e2);
        var byPlaylist = seed.Entry(channel, ScheduleSourceKind.Playlist, playlistId: playlist.Id);
        var wrongKind = seed.Entry(channel, ScheduleSourceKind.Movie, s2e1.Id);
        var emptyList = seed.Entry(channel, ScheduleSourceKind.Playlist, playlistId: seed.Playlist(host.AdminId).Id);
        await using var db = await host.ContextAsync();
        await seed.SaveAsync(db);
        var entries = await db.ScheduleEntries.AsNoTracking().ToListAsync(Ct);

        var sources = await ChannelRatingCalculator.SourceItemsAsync(db, Kinds(host), Admin, entries, Ct);

        Assert.Equal([s1e1.Id, s1e2.Id, s2e1.Id, special.Id], sources.ByEntry[byShow.Id].Select(s => s.ItemId));
        Assert.Equal([s1e1.Id, s1e2.Id], sources.ByEntry[bySeason.Id].Select(s => s.ItemId));
        Assert.Equal([movie.Id], sources.ByEntry[byMovie.Id].Select(s => s.ItemId));
        Assert.Equal([s1e2.Id, s2e1.Id, movie.Id], sources.ByEntry[byPlaylist.Id].Select(s => s.ItemId));
        Assert.Empty(sources.ByEntry[wrongKind.Id]);
        Assert.Empty(sources.ByEntry[emptyList.Id]);
        Assert.Equal(0, sources.Skipped);
        var episode = Assert.Single(sources.ByEntry[byEpisode.Id]);
        Assert.Equal(new SourceItem(s1e1.Id, s1e1Version.Id, VideoKinds.Episode, ItemKindRole.SeriesEntry, show.Id, 1, 1, "S1E1", "The Show", 1_234_567,
            ScheduleSeed.T0.AddDays(1), [0, 300_000, 600_500]) with { ChapterStartsMs = episode.ChapterStartsMs }, episode);
        Assert.Equal([0L, 300_000L, 600_500L], episode.ChapterStartsMs);
        var film = Assert.Single(sources.ByEntry[byMovie.Id]);
        Assert.Null(film.ShowId);
        Assert.Null(film.ShowTitle);
        Assert.Null(film.Season);
        Assert.Equal(1_800_000, film.RuntimeMs);
        Assert.Empty(film.ChapterStartsMs);
        Assert.Equal(new[] { s1e1.Id, s1e2.Id, s2e1.Id, special.Id, movie.Id }.Order(), sources.Eligible.Select(e => e.ItemId));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Removed_too_short_and_unplayable_items_are_skipped_and_counted(DatabaseKind kind)
    {
        await using var host = await ItemHost.StartAsync(kind, postgres);
        var seed = new ScheduleSeed();
        var shows = seed.Library(LibraryTypeNames.Shows);
        var show = seed.Item(shows, VideoKinds.Show, "Show");
        var season = seed.Item(shows, VideoKinds.Season, "Season 1", show, 1);
        var good = seed.Playable(shows, VideoKinds.Episode, "Good", season, 1, rating: 6);
        var removed = seed.Item(shows, VideoKinds.Episode, "Removed", season, 2, rating: 18, removedAt: ScheduleSeed.T0);
        seed.Version(removed);
        var empty = seed.Item(shows, VideoKinds.Episode, "Zero", season, 3, rating: 18);
        seed.Version(empty, runtimeMs: 0);
        var short_ = seed.Item(shows, VideoKinds.Episode, "Short", season, 4, rating: 18);
        seed.Version(short_, runtimeMs: 500);
        var unplayable = seed.Item(shows, VideoKinds.Episode, "Missing", season, 5, rating: 18);
        seed.Version(unplayable, missing: true);
        var removedVersion = seed.Item(shows, VideoKinds.Episode, "Removed version", season, 6, rating: 18);
        seed.Version(removedVersion, removedAt: ScheduleSeed.T0);
        var exactlyOneSecond = seed.Item(shows, VideoKinds.Episode, "One second", season, 7, rating: 6);
        seed.Version(exactlyOneSecond, runtimeMs: 1000);
        var channel = seed.Channel(host.AdminId, 1);
        seed.Entry(channel, ScheduleSourceKind.Season, season.Id);
        await using var db = await host.ContextAsync();
        await seed.SaveAsync(db);

        var rating = await Calculator(host).ComputeAsync(db, channel.Id, Ct);
        var sources = await ChannelRatingCalculator.SourceItemsAsync(db, Kinds(host), Admin, await db.ScheduleEntries.AsNoTracking().ToListAsync(Ct), Ct);

        Assert.Equal([good.Id, exactlyOneSecond.Id], sources.ByEntry.Values.Single().Select(s => s.ItemId));
        Assert.Equal(5, sources.Skipped);
        Assert.Equal(6, rating!.AgeRating);
        Assert.False(rating.HasUnrated);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Default_version_is_the_highest_playable_one(DatabaseKind kind)
    {
        await using var host = await ItemHost.StartAsync(kind, postgres);
        var seed = new ScheduleSeed();
        var movies = seed.Library(LibraryTypeNames.Movies);
        var movie = seed.Item(movies, VideoKinds.Movie, "Movie");
        seed.Version(movie, height: 2160, missing: true);
        var hd = seed.Version(movie, runtimeMs: 5_400_000, height: 1080);
        seed.Version(movie, height: 720);
        var channel = seed.Channel(host.AdminId, 1);
        var entry = seed.Entry(channel, ScheduleSourceKind.Movie, movie.Id);
        await using var db = await host.ContextAsync();
        await seed.SaveAsync(db);

        var sources = await ChannelRatingCalculator.SourceItemsAsync(db, Kinds(host), Admin, [entry], Ct);

        var item = Assert.Single(sources.ByEntry[entry.Id]);
        Assert.Equal(hd.Id, item.VersionId);
        Assert.Equal(5_400_000, item.RuntimeMs);
    }

    [Fact]
    public async Task Twelve_hundred_episodes_on_sqlite_take_a_number_of_queries_per_chunk_of_500()
    {
        await using var host = await ItemHost.StartAsync(DatabaseKind.Sqlite, postgres);
        var seed = new ScheduleSeed();
        var shows = seed.Library(LibraryTypeNames.Shows);
        var show = seed.Item(shows, VideoKinds.Show, "Show");
        var season = seed.Item(shows, VideoKinds.Season, "Season 1", show, 1);
        for (var i = 1; i <= 1200; i++)
            seed.Playable(shows, VideoKinds.Episode, $"E{i}", season, i, rating: 6);
        var channel = seed.Channel(host.AdminId, 1);
        var entry = seed.Entry(channel, ScheduleSourceKind.Show, show.Id);
        await using (var db = await host.ContextAsync())
            await seed.SaveAsync(db);
        var counter = new ScheduleQueryCounter();
        await using var counted = counter.Contexts(host.Db).CreateDbContext();

        ChannelSources sources = ChannelSources.Empty;
        var queries = await counter.CountAsync(async () => sources = await ChannelRatingCalculator.SourceItemsAsync(counted, Kinds(host), Admin, [entry], Ct));

        Assert.Equal(1200, sources.ByEntry[entry.Id].Count);
        Assert.Equal(Enumerable.Range(1, 1200), sources.ByEntry[entry.Id].Select(s => s.Episode!.Value));
        // 1 show query, per 500 items versions and files (no multi-part streams), chapters 3 per 500 versions.
        Assert.Equal(1 + (3 * 2) + (3 * 3), queries);
    }
}
