using System.Globalization;
using System.Net;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Snugshelf.Core.Configuration;
using Snugshelf.Core.Data;
using Snugshelf.Core.Entities;
using Snugshelf.Core.Events;
using Snugshelf.Core.Jobs;
using Snugshelf.Core.Playback;
using Snugshelf.Data.Lifecycle;
using Snugshelf.IntegrationTests.Browse;
using Snugshelf.IntegrationTests.Database;
using Snugshelf.IntegrationTests.Metadata;
using Snugshelf.IntegrationTests.Postgres;
using Snugshelf.LibraryTypes.Video;
using Snugshelf.Metadata.Housekeeping;
using Snugshelf.Streaming.Ffmpeg;
using Snugshelf.Streaming.Trickplay;

namespace Snugshelf.IntegrationTests.Playback;

/// <summary>
/// Vorschaubilder (D126): Job <c>trickplay</c> mit echtem FFmpeg auf einem erzeugten Clip, gemerkte Fehlschläge, Neubau
/// bei geänderter Datei, geleertem Cache und <c>Force</c>, Ausliefern nur an User, die das Item sehen, Aufräumen im
/// <c>housekeeping</c> (auch <c>theme-cache</c>) und Einstellen nach <c>ItemsScanned</c>.
/// </summary>
public sealed class TrickplayTests(PostgresFixture postgres)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Job_writes_ten_frames_480_wide_and_serves_them_only_to_users_who_see_the_item(DatabaseKind kind)
    {
        await using var host = await ItemHost.StartAsync(kind, postgres);
        var root = host.Folder("movies");
        var library = await host.CreateLibraryAsync("Movies", ItemHost.Movies, root);
        var clip = await TestMedia.CreateAsync(root, new TestMediaSpec(Seconds: 10, Width: 640, Height: 360), Ct);
        var (movie, version) = await AddMovieAsync(host, library.Id, clip.Path, TimeSpan.FromSeconds(10));
        var show = await host.AddItemAsync(library.Id, VideoKinds.Show, "Show");
        var viewer = await BrowseSeed.UserAsync(host, library.Id);
        var stranger = await host.AddUserAsync();

        var job = await RebuildAsync(host, library.Id);

        Assert.Equal(Counters(created: 1), JobResults.Read(job.Result));
        var files = host.Host.Services.GetRequiredService<TrickplayFiles>();
        Assert.Equal(Enumerable.Range(0, 10).Select(n => $"{n}.jpg").ToHashSet(StringComparer.Ordinal),
            Directory.GetFiles(files.DirectoryOf(version)).Select(f => Path.GetFileName(f)).ToHashSet(StringComparer.Ordinal));
        Assert.Equal("480x270", await SizeAsync(files.FrameOf(version, 0)));
        Assert.Equal("480x270", await SizeAsync(files.FrameOf(version, 9)));
        await using (var context = await host.ContextAsync())
        {
            var stored = await context.MediaVersions.AsNoTracking().SingleAsync(v => v.Id == version, Ct);
            var file = await context.MediaFiles.AsNoTracking().SingleAsync(f => f.MediaVersionId == version, Ct);
            Assert.Equal((10, TrickplaySources.Of(file)), (stored.TrickplayCount, stored.TrickplaySource));
        }

        var previews = await host.ReadAsync<PreviewsView>(await host.SendAsync(HttpMethod.Get, $"/items/{movie}/previews", userId: viewer));
        Assert.Equal(10, previews.Urls.Count);
        Assert.All(previews.Urls.Select((url, n) => (url, n)), p =>
            Assert.StartsWith($"api/v1/items/{movie}/previews/{p.n.ToString(CultureInfo.InvariantCulture)}?st=", p.url, StringComparison.Ordinal));
        var frame = await host.Client.GetAsync("/" + previews.Urls[3], Ct);
        Assert.Equal(HttpStatusCode.OK, frame.StatusCode);
        Assert.Equal("image/jpeg", frame.Content.Headers.ContentType?.MediaType);
        Assert.Equal(await File.ReadAllBytesAsync(files.FrameOf(version, 3), Ct), await frame.Content.ReadAsByteArrayAsync(Ct));
        Assert.True(frame.Headers.CacheControl is { Private: true, MaxAge: { } age } && age > TimeSpan.Zero);

        // Ein Token gilt nur für sein Bild, ohne Token oder für einen anderen Index 401.
        var swapped = "/" + previews.Urls[3].Replace("/previews/3?", "/previews/4?", StringComparison.Ordinal);
        Assert.Equal(HttpStatusCode.Unauthorized, (await host.Client.GetAsync(swapped, Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await host.Client.GetAsync($"/api/v1/items/{movie}/previews/3", Ct)).StatusCode);

        // Ohne Zugriff auf die Bibliothek 404, auch mit einem eigenen Token; Serien haben keine Vorschau.
        var foreign = await host.SendAsync(HttpMethod.Get, $"/items/{movie}/previews", userId: stranger);
        Assert.Equal(HttpStatusCode.NotFound, foreign.StatusCode);
        Assert.Equal("item.not_found", await ItemHost.CodeAsync(foreign));
        var signer = host.Host.Services.GetRequiredService<Core.Security.IMediaUrlSigner>();
        var strangerToken = Uri.EscapeDataString(signer.SignProviderImage(stranger, 0, $"trickplay:{version:N}:3"));
        Assert.Equal(HttpStatusCode.NotFound, (await host.Client.GetAsync($"/api/v1/items/{movie}/previews/3?st={strangerToken}", Ct)).StatusCode);
        Assert.Empty((await host.ReadAsync<PreviewsView>(await host.SendAsync(HttpMethod.Get, $"/items/{show.Id}/previews", userId: viewer))).Urls);
        Assert.Equal(HttpStatusCode.NotFound, (await host.SendAsync(HttpMethod.Get, $"/items/{Guid.CreateVersion7()}/previews", userId: viewer)).StatusCode);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Failures_are_remembered_until_the_file_changes_the_cache_is_cleared_or_a_rebuild_is_forced(DatabaseKind kind)
    {
        await using var host = await ItemHost.StartAsync(kind, postgres);
        var root = host.Folder("movies");
        var library = await host.CreateLibraryAsync("Movies", ItemHost.Movies, root);
        var clip = await TestMedia.CreateAsync(root, new TestMediaSpec(Seconds: 6), Ct);
        var broken = Path.Combine(root, "Broken.mkv");
        await File.WriteAllBytesAsync(broken, [.. Enumerable.Repeat((byte)0x42, 4096)], Ct);
        var (brokenMovie, brokenVersion) = await AddMovieAsync(host, library.Id, broken, TimeSpan.FromMinutes(90));
        var (_, withoutDuration) = await AddMovieAsync(host, library.Id, clip.Path, null);
        var files = host.Host.Services.GetRequiredService<TrickplayFiles>();

        Assert.Equal(Counters(failed: 1, skipped: 1), JobResults.Read((await RunAsync(host, library.Id)).Result));
        Assert.Equal((0, 0), (await CountAsync(host, brokenVersion), await CountAsync(host, withoutDuration)));
        Assert.False(Directory.Exists(files.DirectoryOf(brokenVersion)));

        Assert.Equal(Counters(), JobResults.Read((await RunAsync(host, library.Id)).Result));

        // Der Scan meldet eine neue Datei an derselben Stelle: neue Größe und mtime.
        File.Copy(clip.Path, broken, overwrite: true);
        var info = new FileInfo(broken);
        await using (var context = await host.ContextAsync())
        {
            await context.MediaFiles.Where(f => f.MediaVersionId == brokenVersion).ExecuteUpdateAsync(u => u
                .SetProperty(f => f.Size, info.Length).SetProperty(f => f.MTime, Data.SnugshelfDbContext.TruncateToMicroseconds(info.LastWriteTimeUtc)), Ct);
            await context.MediaVersions.Where(v => v.Id == brokenVersion).ExecuteUpdateAsync(u => u.SetProperty(v => v.Runtime, TimeSpan.FromSeconds(6)), Ct);
        }
        Assert.Equal(Counters(created: 1), JobResults.Read((await RunAsync(host, library.Id)).Result));
        Assert.Equal(10, await CountAsync(host, brokenVersion));

        Directory.Delete(files.DirectoryOf(brokenVersion), recursive: true);
        Assert.Equal(Counters(created: 1), JobResults.Read((await RunAsync(host, library.Id)).Result));
        Assert.True(files.Complete(brokenVersion, 10));

        Assert.Equal(Counters(created: 1, skipped: 1), JobResults.Read((await RebuildAsync(host, library.Id)).Result));
        Assert.Equal(10, (await host.ReadAsync<PreviewsView>(await host.SendAsync(HttpMethod.Get, $"/items/{brokenMovie}/previews"))).Urls.Count);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Housekeeping_removes_frames_of_gone_versions_and_unreferenced_theme_downloads(DatabaseKind kind)
    {
        await using var host = await ItemHost.StartAsync(kind, postgres);
        var library = await host.CreateLibraryAsync("Movies", ItemHost.Movies, host.Folder("movies"));
        var (_, kept) = await AddMovieAsync(host, library.Id, Path.Combine(host.Folder("movies"), "Kept.mkv"), TimeSpan.FromMinutes(1));
        var (_, removed) = await AddMovieAsync(host, library.Id, Path.Combine(host.Folder("movies"), "Removed.mkv"), TimeSpan.FromMinutes(1));
        await using (var context = await host.ContextAsync())
            await context.MediaVersions.Where(v => v.Id == removed).ExecuteUpdateAsync(u => u.SetProperty(v => v.RemovedAt, DateTimeOffset.UtcNow), Ct);
        var files = host.Host.Services.GetRequiredService<TrickplayFiles>();
        var gone = Guid.CreateVersion7();
        foreach (var version in new[] { kept, removed, gone })
        {
            Directory.CreateDirectory(files.DirectoryOf(version));
            await File.WriteAllBytesAsync(files.FrameOf(version, 0), [1], Ct);
        }
        var oldTemp = Path.Combine(files.Root, $"{gone:D}.old{TrickplayFiles.TempSuffix}");
        var freshTemp = Path.Combine(files.Root, $"{kept:D}.fresh{TrickplayFiles.TempSuffix}");
        Directory.CreateDirectory(oldTemp);
        Directory.CreateDirectory(freshTemp);
        Directory.SetLastWriteTimeUtc(oldTemp, DateTime.UtcNow.AddDays(-2));

        var themes = Path.Combine(host.Host.Services.GetRequiredService<SnugshelfSettings>().Paths.Cache, "themes");
        Directory.CreateDirectory(themes);
        foreach (var name in new[] { "1.mp3", "2.mp3", "3.mp3" })
            await File.WriteAllBytesAsync(Path.Combine(themes, name), [1], Ct);
        var withTheme = await host.AddItemAsync(library.Id, VideoKinds.Show, "Show");
        var removedWithTheme = await host.AddItemAsync(library.Id, VideoKinds.Show, "Gone show", removedAt: DateTimeOffset.UtcNow);
        await using (var context = await host.ContextAsync())
        {
            context.ItemThemes.AddRange(
                new ItemTheme { ItemId = withTheme.Id, State = ThemeState.Downloaded, SourceName = ItemTheme.TvThemesSourceName, Path = "1.mp3", UpdatedAt = DateTimeOffset.UtcNow },
                new ItemTheme { ItemId = removedWithTheme.Id, State = ThemeState.Downloaded, SourceName = ItemTheme.TvThemesSourceName, Path = "3.mp3", UpdatedAt = DateTimeOffset.UtcNow });
            await context.SaveChangesAsync(Ct);
        }

        var steps = host.Host.Services.GetServices<IHousekeepingStep>().ToList();
        await using (var context = await host.ContextAsync())
        {
            var now = new HousekeepingContext(DateTimeOffset.UtcNow);
            Assert.Equal(3, (await steps.OfType<TrickplayCacheStep>().Single().RunAsync(context, now, Ct)).Deleted);
            Assert.Equal(1, (await steps.OfType<ThemeCacheStep>().Single().RunAsync(context, now, Ct)).Deleted);
        }

        Assert.Equal(new[] { kept.ToString("D"), Path.GetFileName(freshTemp) }.Order(StringComparer.Ordinal),
            Directory.GetDirectories(files.Root).Select(Path.GetFileName).Order(StringComparer.Ordinal));
        Assert.Equal(["1.mp3", "3.mp3"], Directory.GetFiles(themes).Select(Path.GetFileName).Order(StringComparer.Ordinal));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Items_scanned_queue_one_trickplay_for_the_library_with_the_items(DatabaseKind kind)
    {
        if (FfmpegTools.Ffmpeg is null)
            Assert.Skip("ffmpeg not found (tools/install-jellyfin-ffmpeg.sh or PATH).");
        await using var host = await ItemHost.StartAsync(kind, postgres);
        var library = await host.CreateLibraryAsync("Movies", ItemHost.Movies, host.Folder("movies"));
        var movie = await host.AddItemAsync(library.Id, VideoKinds.Movie, "Heat");

        host.Host.Services.GetRequiredService<IEventBus>().Publish(new ItemsScanned(library.Id, [movie.Id]));

        var deadline = DateTime.UtcNow + ItemHost.Wait;
        Job? job = null;
        while (job is null)
        {
            await using var context = await host.ContextAsync();
            job = await context.Jobs.AsNoTracking().SingleOrDefaultAsync(j => j.Kind == JobKinds.Trickplay, Ct);
            if (job is null && DateTime.UtcNow > deadline)
                Assert.Fail("No trickplay was queued.");
            if (job is null)
                await Task.Delay(20, Ct);
        }
        Assert.Equal((JobTargetTypes.Library, library.Id), (job.TargetType, job.TargetId));
        var parameters = JsonSerializer.Deserialize<TrickplayJobParameters>(job.Parameters, JobJson.Options)!;
        Assert.Equal([movie.Id], parameters.ItemIds);
        Assert.False(parameters.Force);
    }

    private static Dictionary<string, long> Counters(long created = 0, long failed = 0, long skipped = 0) => new(StringComparer.Ordinal)
    {
        [TrickplayCounters.Created] = created,
        [TrickplayCounters.Failed] = failed,
        [TrickplayCounters.Skipped] = skipped,
    };

    private static async Task<(Guid Item, Guid Version)> AddMovieAsync(ItemHost host, Guid libraryId, string path, TimeSpan? runtime)
    {
        var item = await host.AddItemAsync(libraryId, VideoKinds.Movie, Path.GetFileNameWithoutExtension(path));
        var info = new FileInfo(path);
        await using var context = await host.ContextAsync();
        var version = new MediaVersion { ItemId = item.Id, Runtime = runtime, Height = 360 };
        context.AddRange(version, new MediaFile
        {
            MediaVersionId = version.Id, Path = path, Size = info.Exists ? info.Length : 1,
            MTime = info.Exists ? info.LastWriteTimeUtc : DateTimeOffset.UtcNow,
        });
        await context.SaveChangesAsync(Ct);
        return (item.Id, version.Id);
    }

    private static async Task<int?> CountAsync(ItemHost host, Guid versionId)
    {
        await using var context = await host.ContextAsync();
        return await context.MediaVersions.Where(v => v.Id == versionId).Select(v => v.TrickplayCount).SingleAsync(Ct);
    }

    private static async Task<Job> RebuildAsync(ItemHost host, Guid libraryId)
    {
        var accepted = await host.ReadAsync<Server.Api.JobAccepted>(await host.SendAsync(HttpMethod.Post, $"/libraries/{libraryId}/trickplay"), HttpStatusCode.Accepted);
        return await host.WaitForJobAsync(accepted.JobId);
    }

    private static async Task<Job> RunAsync(ItemHost host, Guid libraryId)
    {
        var scheduler = host.Host.Services.GetRequiredService<IJobScheduler>();
        var queued = await scheduler.EnqueueAsync(JobRequest.Create(JobKinds.Trickplay, JobTargetTypes.Library, libraryId, new TrickplayJobParameters()), Ct);
        return await host.WaitForJobAsync(queued.JobId);
    }

    private static async Task<string> SizeAsync(string jpeg)
    {
        var result = await FfmpegTools.RunAsync(FfmpegTools.Ffprobe!, ["-v", "error", "-show_entries", "stream=width,height", "-of", "csv=p=0:s=x", jpeg],
            TimeSpan.FromSeconds(30), Ct);
        Assert.Equal(0, result.ExitCode);
        return result.Output.Trim();
    }
}
