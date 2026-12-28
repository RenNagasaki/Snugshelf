using System.Net;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Snugshelf.Core.Cleanup;
using Snugshelf.Core.Configuration;
using Snugshelf.Core.Data;
using Snugshelf.Core.Entities;
using Snugshelf.Core.Jobs;
using Snugshelf.Core.Libraries;
using Snugshelf.Core.LiveTv;
using Snugshelf.Core.Playback;
using Snugshelf.Data.Cleanup;
using Snugshelf.IntegrationTests.Database;
using Snugshelf.IntegrationTests.LiveTv.Schedule;
using Snugshelf.IntegrationTests.Metadata;
using Snugshelf.IntegrationTests.Postgres;
using Snugshelf.LibraryTypes.Video;
using Snugshelf.Scanning;
using Snugshelf.Scanning.Triggers;
using Snugshelf.Server.Libraries;
using Snugshelf.Streaming.LiveTv.Schedule;

namespace Snugshelf.IntegrationTests.Addons;

/// <summary>
/// ADDONS.md 9.2 for a library whose type is not registered at this start (the Library fixture installed but disabled):
/// hidden from non-admins, marked for admins, no manual or scheduled scan, refresh or preview, jobs that still reach it
/// succeed without work, armed cleanup rules go to DryRun and channels whose fillers only draw from it get a notice and
/// schedule their content without fillers. Both providers.
/// </summary>
public sealed class LibraryTypeUnavailableTests(PostgresFixture postgres)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private sealed record Scene(Guid Books, Guid Movies, Guid Book, Guid Movie, Guid User, Guid ArmedRule, Guid MoviesRule, Guid BooksChannel, Guid MixedChannel);

    /// <summary>
    /// A books library (type of the disabled fixture) and a movies library, an item in each, a user with access to both,
    /// an armed rule on each library, a channel whose filler draws only from books, one that
    /// also draws from movies and one that names only a clip tag while the clips type is available.
    /// </summary>
    private static async Task<(ItemHost Host, Scene Scene)> StartAsync(DatabaseKind kind, PostgresFixture postgres)
    {
        var db = await TestDatabase.CreateAsync(kind, postgres, Ct);
        await AddonFixtures.InstallAsync(db, AddonFixture.Library, enabled: false);
        var now = DateTimeOffset.UtcNow;
        Library books, movies;
        Guid user, armed, moviesRule, booksChannel, mixedChannel;
        await using (var context = db.CreateContexts().CreateDbContext())
        {
            books = new Library { Name = "Books", Type = "books", CreatedAt = now };
            books.Folders.Add(new LibraryFolder { Path = Path.Combine(db.Root, "media", "books") });
            movies = new Library { Name = "Movies", Type = VideoTypeNames.Movies, CreatedAt = now };
            movies.Folders.Add(new LibraryFolder { Path = Path.Combine(db.Root, "media", "movies") });
            var person = new User { Name = "reader", NameKey = "reader", Role = UserRole.User, CreatedAt = now };
            context.AddRange(books, movies, person);
            context.UserLibraryAccess.AddRange(
                new UserLibraryAccess { UserId = person.Id, LibraryId = books.Id },
                new UserLibraryAccess { UserId = person.Id, LibraryId = movies.Id });
            var rule = Rule("Old books", now);
            var other = Rule("Old movies", now);
            context.CleanupRules.AddRange(rule, other);
            context.CleanupRuleLibraries.AddRange(
                new CleanupRuleLibrary { RuleId = rule.Id, LibraryId = books.Id },
                new CleanupRuleLibrary { RuleId = rule.Id, LibraryId = movies.Id },
                new CleanupRuleLibrary { RuleId = other.Id, LibraryId = movies.Id });
            var booksPreset = Preset(person.Id, "Book ads", books.Id, now);
            var moviesPreset = Preset(person.Id, "Movie ads", movies.Id, now);
            var onlyBooks = Channel(person.Id, 1, "Reading TV", now);
            var mixed = Channel(person.Id, 2, "Mixed TV", now);
            var tagPreset = Preset(person.Id, "Tagged ads", null, now);
            tagPreset.ClipTag = "ads";
            var tagged = Channel(person.Id, 3, "Tagged TV", now);
            context.AddRange(booksPreset, moviesPreset, tagPreset, onlyBooks, mixed, tagged);
            context.ChannelFillers.AddRange(
                new ChannelFiller { ChannelId = onlyBooks.Id, Role = FillerRole.PreRoll, FillerPresetId = booksPreset.Id },
                new ChannelFiller { ChannelId = mixed.Id, Role = FillerRole.PreRoll, FillerPresetId = booksPreset.Id },
                new ChannelFiller { ChannelId = mixed.Id, Role = FillerRole.Tail, FillerPresetId = moviesPreset.Id },
                new ChannelFiller { ChannelId = tagged.Id, Role = FillerRole.PreRoll, FillerPresetId = tagPreset.Id });
            await context.SaveChangesAsync(Ct);
            (user, armed, moviesRule, booksChannel, mixedChannel) = (person.Id, rule.Id, other.Id, onlyBooks.Id, mixed.Id);
        }
        var host = await AddonFixtures.StartAsync(db, null, ("Library:FileWatcher", "false"));
        var book = await host.AddItemAsync(books.Id, ItemKind.Parse("booklet"), "Pamphlet", file: Path.Combine(db.Root, "media", "books", "Pamphlet.pdf"));
        var movie = await host.AddItemAsync(movies.Id, VideoKinds.Movie, "Heat", file: Path.Combine(db.Root, "media", "movies", "Heat.mkv"));
        return (host, new Scene(books.Id, movies.Id, book.Id, movie.Id, user, armed, moviesRule, booksChannel, mixedChannel));
    }

    private static CleanupRule Rule(string name, DateTimeOffset now) => new()
    {
        Name = name, NameKey = User.NormalizeName(name), DryRun = false, ArmedAt = now, GraceDays = 7, Action = CleanupAction.MoveToTrash,
        Scope = CleanupScope.Movie, CreatedAt = now, ChangedAt = now,
    };

    private static FillerPreset Preset(Guid owner, string name, Guid? libraryId, DateTimeOffset now) => new()
    {
        OwnerUserId = owner, Name = name, Role = FillerRole.PreRoll, Condition = FillerCondition.Always, ClipLibraryId = libraryId,
        CreatedAt = now, UpdatedAt = now,
    };

    private static Channel Channel(Guid owner, int number, string name, DateTimeOffset now) => new()
    {
        Number = number, Name = name, OwnerUserId = owner, Visibility = ChannelVisibility.AllUsers, Epoch = now, TimeZone = "UTC",
        ProfileKey = "1080p", CreatedAt = now, UpdatedAt = now,
    };

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Non_admins_do_not_see_the_library_or_its_items_and_admins_see_it_marked(DatabaseKind kind)
    {
        var (host, scene) = await StartAsync(kind, postgres);
        await using var _ = host;

        var userList = await host.ReadAsync<List<LibraryView>>(await host.SendAsync(HttpMethod.Get, "/libraries", userId: scene.User));
        var adminList = await host.ReadAsync<List<LibraryView>>(await host.SendAsync(HttpMethod.Get, "/libraries"));

        Assert.Equal([scene.Movies], userList.Select(l => l.Id));
        Assert.Equal([("Books", false), ("Movies", true)], adminList.Select(l => (l.Name, l.TypeAvailable)));
        Assert.Equal(HttpStatusCode.NotFound, (await host.SendAsync(HttpMethod.Get, $"/libraries/{scene.Books}", userId: scene.User)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await host.SendAsync(HttpMethod.Get, $"/items/{scene.Book}", userId: scene.User)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await host.SendAsync(HttpMethod.Get, $"/items/{scene.Movie}", userId: scene.User)).StatusCode);
        var viewer = await host.Host.Services.GetRequiredService<Core.Items.IItemVisibilityCache>().GetViewerAsync(scene.User, Ct);
        Assert.Equal([scene.Movies], viewer!.LibraryIds);
        Assert.False(await host.Host.Services.GetRequiredService<Core.Items.IItemVisibilityCache>().CanSeeItemAsync(scene.User, scene.Book, Ct));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Manual_scan_refresh_preview_and_edit_answer_409_and_the_types_of_other_libraries_still_run(DatabaseKind kind)
    {
        var (host, scene) = await StartAsync(kind, postgres);
        await using var _ = host;

        foreach (var path in (string[])["scan", "refresh", "trickplay"])
        {
            var response = await host.SendAsync(HttpMethod.Post, $"/libraries/{scene.Books}/{path}");
            Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
            Assert.Equal(LibraryService.TypeUnavailableCode, await ItemHost.CodeAsync(response));
        }
        var job = await host.SendAsync(HttpMethod.Post, "/jobs", new { kind = JobKinds.Scan, libraryId = scene.Books });
        Assert.Equal(LibraryService.TypeUnavailableCode, await ItemHost.CodeAsync(job));
        var edit = await host.SendAsync(HttpMethod.Put, $"/libraries/{scene.Books}", new { name = "Renamed" });
        Assert.Equal(HttpStatusCode.Conflict, edit.StatusCode);
        Assert.Equal(LibraryService.TypeUnavailableCode, await ItemHost.CodeAsync(edit));
        Assert.Equal(HttpStatusCode.Accepted, (await host.SendAsync(HttpMethod.Post, $"/libraries/{scene.Movies}/refresh")).StatusCode);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Scan_refresh_and_trickplay_jobs_of_the_library_succeed_with_the_type_unavailable_counter(DatabaseKind kind)
    {
        var (host, scene) = await StartAsync(kind, postgres);
        await using var _ = host;
        var scheduler = host.Host.Services.GetRequiredService<IJobScheduler>();

        var results = new List<string?>();
        foreach (var request in (JobRequest[])
        [
            JobRequest.Create(JobKinds.Scan, JobTargetTypes.Library, scene.Books, new ScanJobParameters(null, ScanTriggers.Manual)),
            new JobRequest(JobKinds.MetadataRefresh, JobTargetTypes.Library, scene.Books),
            JobRequest.Create(JobKinds.Trickplay, JobTargetTypes.Library, scene.Books, new TrickplayJobParameters()),
        ])
        {
            var enqueued = await scheduler.EnqueueAsync(request, Ct);
            results.Add((await host.WaitForJobAsync(enqueued.JobId)).Result);
        }

        Assert.Equal(["""{"typeUnavailable":1}""", """{"typeUnavailable":1}""", """{"typeUnavailable":1}"""], results);
        await using var context = await host.ContextAsync();
        Assert.Equal(1, await context.Items.CountAsync(i => i.LibraryId == scene.Books && i.RemovedAt == null, Ct));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task The_scan_schedule_skips_the_library(DatabaseKind kind)
    {
        var (host, scene) = await StartAsync(kind, postgres);
        await using var _ = host;
        await using (var db = await host.ContextAsync())
            await db.Libraries.ExecuteUpdateAsync(s => s.SetProperty(l => l.ScanSchedule, "* * * * *"), Ct);

        var now = DateTimeOffset.UtcNow;
        await host.Host.Services.GetRequiredService<ScanTriggerService>()
            .SyncAsync(host.Host.Services.GetRequiredService<SnugshelfSettings>(), TimeZoneInfo.Utc, now.AddMinutes(-5), now, Ct);

        await using var check = await host.ContextAsync();
        Assert.Equal([(Guid?)scene.Movies], await check.Jobs.Where(j => j.Kind == JobKinds.Scan).Select(j => j.TargetId).ToListAsync(Ct));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Armed_rules_of_the_library_go_to_dry_run_and_only_channels_with_only_its_fillers_get_a_notice(DatabaseKind kind)
    {
        var (host, scene) = await StartAsync(kind, postgres);
        await using var _ = host;

        await using var context = await host.ContextAsync();
        var rules = await context.CleanupRules.AsNoTracking().OrderBy(r => r.Name).Select(r => new { r.Id, r.DryRun, r.DryRunReason }).ToListAsync(Ct);
        Assert.Equal(
            [(scene.ArmedRule, true, CleanupDryRunReasons.LibraryTypeUnavailable), (scene.MoviesRule, false, (string?)null)],
            rules.Select(r => (r.Id, r.DryRun, r.DryRunReason)));
        Assert.Equal([CleanupRuleTransitions.NoticeScope(scene.ArmedRule)],
            (await host.NoticesAsync(CleanupDryRunReasons.LibraryTypeUnavailable)).Select(n => n.Scope));
        var fillers = await host.NoticesAsync(LiveTvNotices.FillersUnavailable);
        Assert.Equal([(scene.BooksChannel.ToString("D"), AdminNoticeSeverity.Warning)], fillers.Select(n => (n.Scope, n.Severity)));
        Assert.Contains("Channel 'Reading TV' plays no fillers", fillers[0].Message, StringComparison.Ordinal);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task A_channel_whose_fillers_only_draw_from_the_library_schedules_its_content_without_fillers(DatabaseKind kind)
    {
        var start = new DateTimeOffset(2026, 12, 2, 10, 0, 0, TimeSpan.Zero);
        var db = await TestDatabase.CreateAsync(kind, postgres, Ct);
        await AddonFixtures.InstallAsync(db, AddonFixture.Library, enabled: false);
        await using var host = await AddonFixtures.StartAsync(db, s =>
        {
            s.AddSingleton<TimeProvider>(new ManualClock(start));
            s.AddSingleton<IChannelScheduleRequests>(new LiveTvApiRig.RecordingRequests());
        }, ("Library:FileWatcher", "false"));
        host.Host.Services.GetRequiredService<SnugshelfSettings>().LiveTv.HorizonHours = 2;

        var scene = new ScheduleScene();
        var movie = scene.Movie(scene.Library(VideoTypeNames.Movies), "Heat", 50);
        var ad = scene.Clip(scene.Library(VideoTypeNames.Clips), "Ad", 30_000, null, "ads");
        var books = scene.Library("books");
        var booklet = scene.Seed.Item(books, ItemKind.Parse("booklet"), "Pamphlet", createdAt: ScheduleScene.Early);
        scene.Seed.Version(booklet, 30_000);
        var booksOnly = scene.Channel(host.AdminId, start);
        scene.Entry(scene.Block(booksOnly, ScheduleScene.EveryDay, 0), ScheduleSourceKind.Movie, movie.Id);
        var booksPreset = scene.Preset(host.AdminId, FillerRole.PreRoll, "ads");
        booksPreset.ClipLibraryId = books.Id;
        scene.Filler(booksOnly, booksPreset);
        var withClips = scene.Channel(host.AdminId, start);
        scene.Entry(scene.Block(withClips, ScheduleScene.EveryDay, 0), ScheduleSourceKind.Movie, movie.Id);
        scene.Filler(withClips, scene.Preset(host.AdminId, FillerRole.PreRoll, "ads"));
        await using (var context = await host.ContextAsync())
        {
            await scene.SaveAsync(context);
            context.ClipTags.Add(new ClipTag { ItemId = booklet.Id, Tag = "ads", Source = ClipTagSource.Manual });
            await context.SaveChangesAsync(Ct);
        }

        var builder = host.Host.Services.GetRequiredService<ChannelScheduleBuilder>();
        await builder.RunAsync(booksOnly.Id, ChannelScheduleOperation.Extend, null, Ct);
        await builder.RunAsync(withClips.Id, ChannelScheduleOperation.Extend, null, Ct);

        await using var check = await host.ContextAsync();
        async Task<List<(DateTimeOffset StartsAt, ProgramRole Role, Guid? ItemId)>> ProgramsAsync(Guid channel) =>
        [
            .. (await check.ChannelPrograms.AsNoTracking().Where(p => p.ChannelId == channel).ToListAsync(Ct))
                .Select(p => (new DateTimeOffset(p.StartsAt.UtcTicks, TimeSpan.Zero), p.Role, p.ItemId)).OrderBy(p => p.Item1),
        ];
        Assert.Equal(
            [
                (start, ProgramRole.PreRoll, (Guid?)ad.Id), (start.AddSeconds(30), ProgramRole.Content, movie.Id),
                (start.AddSeconds(3030), ProgramRole.PreRoll, ad.Id), (start.AddSeconds(3060), ProgramRole.Content, movie.Id),
                (start.AddSeconds(6060), ProgramRole.PreRoll, ad.Id), (start.AddSeconds(6090), ProgramRole.Content, movie.Id),
            ],
            await ProgramsAsync(withClips.Id));
        Assert.Equal(
            [
                (start, ProgramRole.Content, (Guid?)movie.Id), (start.AddMinutes(50), ProgramRole.Content, movie.Id),
                (start.AddMinutes(100), ProgramRole.Content, movie.Id),
            ],
            await ProgramsAsync(booksOnly.Id));
    }
}
