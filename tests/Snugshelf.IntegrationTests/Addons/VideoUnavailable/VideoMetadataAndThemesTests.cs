using System.Net;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Snugshelf.Core.Data;
using Snugshelf.Core.Entities;
using Snugshelf.Core.Jobs;
using Snugshelf.Core.Metadata;
using Snugshelf.Core.Metadata.Providers;
using Snugshelf.IntegrationTests.Database;
using Snugshelf.IntegrationTests.Metadata;
using Snugshelf.IntegrationTests.Postgres;
using Snugshelf.LibraryTypes.Video;
using Snugshelf.Metadata.Items;
using Snugshelf.Server.Settings;

namespace Snugshelf.IntegrationTests.Addons.VideoUnavailable;

/// <summary>
/// ADDONS.md 9.2, the refresh part of row "Libraries of a disabled library type" and row "Theme sources" for the source
/// <c>tvthemes</c> of the bundled <c>snugshelf.video</c>, and the provider of another addon for a video kind. Both providers.
/// </summary>
public sealed class VideoMetadataAndThemesTests(PostgresFixture postgres)
{
    private static readonly byte[] TvTheme = [0x49, 0x44, 0x33, 0x04, 0x04];

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private sealed record ShowScene(Guid Library, Guid Show, string Folder);

    private static async Task<(ItemHost Host, ShowScene Scene)> StartShowAsync(DatabaseKind kind, PostgresFixture postgres, Action<IServiceCollection> services)
    {
        var host = await VideoSwitch.StartAsync(kind, postgres, services);
        await host.ReadAsync<ServerSettingsView>(await host.SendAsync(HttpMethod.Put, "/server-settings", new { metadataLanguage = "en-US", themeDownload = true }));
        var shows = host.Folder("shows");
        var folder = Path.Combine(shows, "Game of Thrones (2011)");
        var season = Path.Combine(folder, "Season 01");
        Directory.CreateDirectory(season);
        await WriteNfoAsync(folder, "First plot.");
        await File.WriteAllBytesAsync(Path.Combine(folder, "theme.de.mp3"), [0x49, 0x44, 0x33, 0x04, 0x01], Ct);
        var library = await host.CreateLibraryAsync("Shows", VideoTypeNames.Shows, shows);
        var show = await host.AddItemAsync(library.Id, VideoKinds.Show, "Game of Thrones");
        var seasonItem = await host.AddItemAsync(library.Id, VideoKinds.Season, "Season 1", show.Id, index: 1);
        var episode = Path.Combine(season, "Game of Thrones - S01E01.mkv");
        await File.WriteAllTextAsync(episode, "", Ct);
        await host.AddItemAsync(library.Id, VideoKinds.Episode, "Episode 1", seasonItem.Id, episode, 1, library.Folders[0].Id);
        await host.RefreshItemAsync(show.Id);
        Assert.Equal("First plot.", await SummaryAsync(host, show.Id));
        Assert.Equal([ItemTheme.LocalSourceName, "snugshelf.video:tvthemes"], (await ThemesAsync(host, show.Id)).Select(t => t.Source));
        return (host, new ShowScene(library.Id, show.Id, folder));
    }

    private static Task WriteNfoAsync(string folder, string plot) => File.WriteAllTextAsync(Path.Combine(folder, "tvshow.nfo"),
        $"""<tvshow><title>Game of Thrones</title><plot>{plot}</plot><uniqueid type="tvdb">121361</uniqueid></tvshow>""", Ct);

    private static async Task<string?> SummaryAsync(ItemHost host, Guid item)
    {
        await using var db = await host.ContextAsync();
        return await db.Items.Where(i => i.Id == item).Select(i => i.Summary).SingleAsync(Ct);
    }

    private static async Task<List<(string Source, ThemeState State, string Path)>> ThemesAsync(ItemHost host, Guid item)
    {
        await using var db = await host.ContextAsync();
        return [.. (await db.ItemThemes.AsNoTracking().Where(t => t.ItemId == item).ToListAsync(Ct)).OrderBy(t => t.SourceName, StringComparer.Ordinal)
            .Select(t => (t.SourceName, t.State, t.Path))];
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Metadata_refresh_skips_a_video_library_and_metadata_and_theme_rows_stay_until_the_addon_is_back(DatabaseKind kind)
    {
        var web = new FakeWeb().Bytes("/121361.mp3", TvTheme, "audio/mpeg");
        void Services(IServiceCollection s) => FakeProviders.Use(s, web, withTmdb: false);
        var (first, scene) = await StartShowAsync(kind, postgres, Services);
        var themes = await ThemesAsync(first, scene.Show);
        Assert.Equal(["nfo", "tmdb"], EffectiveList(first, VideoTypeNames.Shows));

        var disabled = await first.RestartWithVideoAsync(false, Services);

        await WriteNfoAsync(scene.Folder, "Second plot.");
        foreach (var type in new[] { VideoTypeNames.Movies, VideoTypeNames.Shows, VideoTypeNames.Clips })
            Assert.Empty(EffectiveList(disabled, type));
        Assert.Equal((HttpStatusCode.Conflict, "library.type_unavailable"), await disabled.ProblemAsync(HttpMethod.Post, $"/libraries/{scene.Library}/refresh"));
        var jobs = disabled.Host.Services.GetRequiredService<IJobScheduler>();
        foreach (var request in new[]
        {
            new JobRequest(JobKinds.MetadataRefresh, JobTargetTypes.Library, scene.Library),
            JobRequest.Create(JobKinds.MetadataRefresh, JobTargetTypes.Item, scene.Show, new MetadataRefreshJobParameters()),
        })
        {
            var queued = await jobs.EnqueueAsync(request, Ct);
            Assert.Equal((request.TargetType, """{"typeUnavailable":1}"""), (request.TargetType, (await disabled.WaitForJobAsync(queued.JobId)).Result));
        }
        Assert.Equal("First plot.", await SummaryAsync(disabled, scene.Show));
        Assert.Equal(themes, await ThemesAsync(disabled, scene.Show));

        await using var back = await disabled.RestartWithVideoAsync(true, Services);

        Assert.Equal(["nfo", "tmdb"], EffectiveList(back, VideoTypeNames.Shows));
        Assert.Equal(themes, await ThemesAsync(back, scene.Show));
        await back.RefreshItemAsync(scene.Show);
        Assert.Equal("Second plot.", await SummaryAsync(back, scene.Show));
        Assert.Equal(themes, await ThemesAsync(back, scene.Show));
    }

    /// <summary>Between disabling and the restart the library is still refreshed, so the refreshed show loses the addon's theme.</summary>
    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Until_the_restart_the_tvthemes_row_stays_until_a_refresh_removes_it_and_the_local_row_stays(DatabaseKind kind)
    {
        var web = new FakeWeb().Bytes("/121361.mp3", TvTheme, "audio/mpeg");
        var (host, scene) = await StartShowAsync(kind, postgres, s => FakeProviders.Use(s, web, withTmdb: false));
        await using var _ = host;
        var themes = await ThemesAsync(host, scene.Show);
        var asked = web.Requests.Count(r => r == "/121361.mp3");

        await host.SetVideoAsync(false);

        Assert.Equal(themes, await ThemesAsync(host, scene.Show));
        await host.RefreshItemAsync(scene.Show);
        Assert.Equal(themes.Where(t => t.Source == ItemTheme.LocalSourceName), await ThemesAsync(host, scene.Show));
        Assert.Equal(asked, web.Requests.Count(r => r == "/121361.mp3"));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task An_addon_provider_for_movies_loads_with_the_video_addon_enabled_and_disabled(DatabaseKind kind)
    {
        static void Services(IServiceCollection s) => FakeProviders.Use(s, new FakeWeb(), withTmdb: false);
        var enabled = await VideoSwitch.StartAsync(kind, postgres, Services, AddonFixture.Full);
        var library = await enabled.CreateLibraryAsync("Movies", VideoTypeNames.Movies, enabled.Folder("movies"), new { metadataProviders = new[] { "fullmeta" } });
        var movie = await enabled.AddItemAsync(library.Id, VideoKinds.Movie, "The Matrix", file: Path.Combine(enabled.Folder("movies"), "m.mkv"));
        await enabled.RefreshItemAsync(movie.Id);
        var view = await enabled.ReadAsync<ItemView>(await enabled.SendAsync(HttpMethod.Get, $"/items/{movie.Id}"));
        Assert.Equal(("Summary from fullmeta.", (int?)77), (view.Summary, view.Rating));
        Assert.Equal(["movie"], await KindsAsync(enabled, "fullmeta"));
        Assert.DoesNotContain(ProviderLoaderTests.AbsentKinds(enabled), k => k.Provider == "fullmeta");

        var disabled = await enabled.RestartWithVideoAsync(false, Services);

        Assert.Equal(AddonStatus.Loaded, (await AddonFixtures.StateAsync(disabled.Db, AddonFixture.Full.Id)).Status);
        Assert.Empty(await disabled.NoticesAsync("addon.load_failed"));
        Assert.Empty(await KindsAsync(disabled, "fullmeta"));
        Assert.Contains((AddonFixture.Full.Id, "fullmeta", "movie"), ProviderLoaderTests.AbsentKinds(disabled));
        Assert.Equal("Summary from fullmeta.", await SummaryAsync(disabled, movie.Id));

        await using var back = await disabled.RestartWithVideoAsync(true, Services);
        Assert.Equal(["movie"], await KindsAsync(back, "fullmeta"));
        Assert.Equal(["fullmeta"], (await back.JsonAsync($"/libraries/{library.Id}"))["settings"]!["MetadataProviders"]!.AsArray().Select(p => (string)p!));
    }

    private static async Task<List<string>> KindsAsync(ItemHost host, string provider)
    {
        var providers = (await host.JsonAsync("/metadata-providers"))["providers"]!.AsArray();
        return [.. providers.Single(p => (string)p!["id"]! == provider)!["kinds"]!.AsArray().Select(k => (string)k!)];
    }

    private static IEnumerable<string> EffectiveList(ItemHost host, string type) =>
        host.Host.Services.GetRequiredService<IMetadataProviderRegistry>().EffectiveList(type, null).Select(p => p.Id);
}
