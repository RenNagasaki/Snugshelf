using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Snugshelf.Addons.Abstractions;
using Snugshelf.Addons.Abstractions.Building;
using Snugshelf.Addons.Abstractions.Themes;
using Snugshelf.Core.Data;
using Snugshelf.Core.Entities;
using Snugshelf.Core.Metadata;
using Snugshelf.IntegrationTests.Database;
using Snugshelf.IntegrationTests.Metadata;
using Snugshelf.IntegrationTests.Postgres;
using Snugshelf.LibraryTypes.Video;
using Snugshelf.Metadata.Items;
using Snugshelf.Metadata.Themes;
using Snugshelf.Server.Settings;

namespace Snugshelf.IntegrationTests.Addons;

/// <summary>
/// Addon theme sources (contract 1.1.0, D162): the Full fixture's source <c>themes</c> for movies and shows, downloads
/// filtered by language, selection per user, a failing source keeps its rows, a disabled addon loses them, and the
/// longest source name fits <see cref="ItemTheme.SourceName"/>. Both providers.
/// </summary>
public sealed class ThemeSourceTests(PostgresFixture postgres)
{
    private const string FullSource = "org.example.full:themes";
    private const string Base = "https://themes.example.org/full/";

    private static readonly byte[] Movie = [0x49, 0x44, 0x33, 0x04, 0x01];
    private static readonly byte[] MovieFrench = [0x4F, 0x67, 0x67, 0x53, 0x02];
    private static readonly byte[] Series = [0x49, 0x44, 0x33, 0x04, 0x03];
    private static readonly byte[] TvThemes = [0x49, 0x44, 0x33, 0x04, 0x04];

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static FakeWeb Web() => new FakeWeb()
        .Bytes("/full/movie-603.de.mp3", Movie, "audio/mpeg")
        .Bytes("/full/movie-603.fr.ogg", MovieFrench, "audio/ogg")
        .Bytes("/full/series-1399.de.mp3", Series, "audio/mpeg")
        .Bytes("/121361.mp3", TvThemes, "audio/mpeg");

    private static string Name(string url, string mediaType) => ThemeFiles.DownloadNameFor(FullSource, new Uri(url), mediaType)!;

    private static async Task<ItemHost> StartAsync(TestDatabase db, FakeWeb web)
    {
        var host = await AddonFixtures.StartAsync(db, s => FakeProviders.Use(s, web, withTmdb: false));
        await host.ReadAsync<ServerSettingsView>(await host.SendAsync(HttpMethod.Put, "/server-settings", new { metadataLanguage = "en-US", themeDownload = true }));
        return host;
    }

    private static async Task<(Guid Library, Guid Movie, Guid Show)> SeedAsync(ItemHost host)
    {
        var movies = host.Folder("movies");
        var movieLibrary = await host.CreateLibraryAsync("Movies", ItemHost.Movies, movies);
        var movieFolder = Path.Combine(movies, "The Matrix (1999)");
        Directory.CreateDirectory(movieFolder);
        await File.WriteAllTextAsync(Path.Combine(movieFolder, "The Matrix (1999).nfo"),
            """<movie><title>The Matrix</title><uniqueid type="tmdb" default="true">603</uniqueid></movie>""", Ct);
        var movie = await host.AddItemAsync(movieLibrary.Id, VideoKinds.Movie, "The Matrix", file: Path.Combine(movieFolder, "The Matrix (1999).mkv"));
        await using (var context = await host.ContextAsync())
            await context.Items.Where(i => i.Id == movie.Id).ExecuteUpdateAsync(s => s.SetProperty(i => i.OriginalLanguage, "fr"), Ct);

        var shows = host.Folder("shows");
        var showLibrary = await host.CreateLibraryAsync("Shows", ItemHost.Shows, shows);
        var showFolder = Path.Combine(shows, "Game of Thrones (2011)");
        var seasonFolder = Path.Combine(showFolder, "Season 01");
        Directory.CreateDirectory(seasonFolder);
        await File.WriteAllTextAsync(Path.Combine(showFolder, "tvshow.nfo"),
            """<tvshow><title>Game of Thrones</title><uniqueid type="tvdb">121361</uniqueid><uniqueid type="tmdb">1399</uniqueid></tvshow>""", Ct);
        var show = await host.AddItemAsync(showLibrary.Id, VideoKinds.Show, "Game of Thrones");
        var season = await host.AddItemAsync(showLibrary.Id, VideoKinds.Season, "Season 1", show.Id, index: 1);
        var episode = Path.Combine(seasonFolder, "Game of Thrones - S01E01.mkv");
        await File.WriteAllTextAsync(episode, "", Ct);
        await host.AddItemAsync(showLibrary.Id, VideoKinds.Episode, "Episode 1", season.Id, episode, 1, showLibrary.Folders[0].Id);
        return (movieLibrary.Id, movie.Id, show.Id);
    }

    private static async Task<List<(string Source, string? Language, ThemeState State, string Path)>> RowsAsync(ItemHost host, Guid itemId)
    {
        await using var context = await host.ContextAsync();
        return [.. (await context.ItemThemes.AsNoTracking().Where(t => t.ItemId == itemId).ToListAsync(Ct))
            .OrderBy(t => t.SourceName, StringComparer.Ordinal).ThenBy(t => t.Language is not null).ThenBy(t => t.Language, StringComparer.Ordinal)
            .Select(t => (t.SourceName, t.Language, t.State, t.Path))];
    }

    private static async Task<byte[]> PlayAsync(ItemHost host, Guid itemId, Guid userId)
    {
        var item = await host.ReadAsync<ItemView>(await host.SendAsync(HttpMethod.Get, $"/items/{itemId}", userId: userId));
        return await (await host.Client.GetAsync("/" + item.ThemeUrl, Ct)).Content.ReadAsByteArrayAsync(Ct);
    }

    private static async Task<Guid> GermanUserAsync(ItemHost host, bool ownLanguage)
    {
        var user = await host.AddUserAsync();
        await using (var context = await host.ContextAsync())
        {
            var library = await context.Libraries.Select(l => l.Id).ToListAsync(Ct);
            Assert.Equal(System.Net.HttpStatusCode.OK, (await host.SendAsync(HttpMethod.Put, $"/users/{user}/libraries", new { libraryIds = library })).StatusCode);
        }
        Assert.Equal(System.Net.HttpStatusCode.OK, (await host.SendAsync(HttpMethod.Put, "/users/me/language", new { language = "de" }, user)).StatusCode);
        Assert.Equal(System.Net.HttpStatusCode.OK, (await host.SendAsync(HttpMethod.Put, "/users/me/theme-language", new { ownLanguage }, user)).StatusCode);
        return user;
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task The_addon_source_serves_movies_and_shows_filtered_by_language_and_its_variants_are_selectable(DatabaseKind kind)
    {
        var web = Web();
        var db = await TestDatabase.CreateAsync(kind, postgres, Ct);
        await AddonFixtures.InstallAsync(db, AddonFixture.Full);
        await using var host = await StartAsync(db, web);
        var (_, movie, show) = await SeedAsync(host);

        await host.RefreshItemAsync(movie);
        await host.RefreshItemAsync(show);

        // German (UI language, upper case normalized) and French (original) kept; the second German one never fetched.
        Assert.Equal(
            [
                (FullSource, "de", ThemeState.Downloaded, Name(Base + "movie-603.de.mp3", "audio/mpeg")),
                (FullSource, "fr", ThemeState.Downloaded, Name(Base + "movie-603.fr.ogg", "audio/ogg")),
            ],
            await RowsAsync(host, movie));
        Assert.Equal(
            [
                (FullSource, (string?)"de", ThemeState.Downloaded, Name(Base + "series-1399.de.mp3", "audio/mpeg")),
                (ItemTheme.TvThemesSourceName, null, ThemeState.Downloaded, "121361.mp3"),
            ],
            await RowsAsync(host, show));
        Assert.DoesNotContain(web.Requests, r => r.Contains("second", StringComparison.Ordinal));
        Assert.DoesNotContain(web.Requests, r => r.StartsWith("/full/series-1399.fr", StringComparison.Ordinal));
        Assert.Equal(2, (await host.CountersAsync())["themes"]);

        // Option off: the original language (movie fr), for an unknown original the language-less tvthemes theme.
        var off = await GermanUserAsync(host, ownLanguage: false);
        Assert.Equal(MovieFrench, await PlayAsync(host, movie, off));
        Assert.Equal(TvThemes, await PlayAsync(host, show, off));
        var on = await GermanUserAsync(host, ownLanguage: true);
        Assert.Equal(Movie, await PlayAsync(host, movie, on));
        Assert.Equal(Series, await PlayAsync(host, show, on));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task A_throwing_source_keeps_its_rows_and_a_disabled_addon_loses_them_without_a_restart(DatabaseKind kind)
    {
        var web = Web();
        var db = await TestDatabase.CreateAsync(kind, postgres, Ct);
        await AddonFixtures.InstallAsync(db, AddonFixture.Full);
        await using var host = await StartAsync(db, web);
        var (_, _, show) = await SeedAsync(host);
        var local = Path.Combine(host.Folder("shows"), "Game of Thrones (2011)", "theme.fr.mp3");
        await File.WriteAllBytesAsync(local, MovieFrench, Ct);
        await host.RefreshItemAsync(show);
        var full = (FullSource, (string?)"de", ThemeState.Downloaded, Name(Base + "series-1399.de.mp3", "audio/mpeg"));
        var tvthemes = (ItemTheme.TvThemesSourceName, (string?)null, ThemeState.Downloaded, "121361.mp3");
        var french = (ItemTheme.LocalSourceName, (string?)"fr", ThemeState.Local, local);
        Assert.Equal([french, full, tvthemes], await RowsAsync(host, show));

        await host.SwitchAsync("theme-throws");
        await host.RefreshItemAsync(show);

        Assert.Equal([french, full, tvthemes], await RowsAsync(host, show));
        Assert.Equal(2, (await host.CountersAsync())["themes"]);

        // Disabled while still loaded: availability no longer counts it, the next refresh drops its rows only.
        Assert.Equal(System.Net.HttpStatusCode.OK,
            (await host.SendAsync(HttpMethod.Put, $"/addons/{AddonFixture.Full.Id}/enabled", new { enabled = false })).StatusCode);
        await host.RefreshItemAsync(show);

        Assert.Equal([french, tvthemes], await RowsAsync(host, show));
        Assert.Equal(2, (await host.CountersAsync())["themes"]);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task The_longest_addon_id_and_source_name_fit_the_stored_source_name(DatabaseKind kind)
    {
        var id = "org.example." + new string('x', 88);
        var name = new string('t', 64);
        var web = Web();
        var db = await TestDatabase.CreateAsync(kind, postgres, Ct);
        await InstallThrowawayAsync(db, id, typeof(LongThemeSourceAddon), name);
        await using var host = await StartAsync(db, web);
        var (_, movie, _) = await SeedAsync(host);

        await host.RefreshItemAsync(movie);

        var source = id + ":" + name;
        Assert.Equal(165, source.Length);
        Assert.Equal(
            [(source, "de", ThemeState.Downloaded, ThemeFiles.DownloadNameFor(source, new Uri(Base + "movie-603.de.mp3"), "audio/mpeg")!)],
            await RowsAsync(host, movie));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Tvthemes_is_asked_and_heard_before_the_source_of_an_addon_whose_id_sorts_earlier(DatabaseKind kind)
    {
        const string id = "org.example.anthems";
        var db = await TestDatabase.CreateAsync(kind, postgres, Ct);
        await InstallThrowawayAsync(db, id, typeof(AnthemsAddon), "anthems");
        await using var host = await StartAsync(db, Web());
        var (_, _, show) = await SeedAsync(host);

        await host.RefreshItemAsync(show);

        Assert.Equal(["snugshelf.video:tvthemes", "org.example.anthems:anthems"],
            (await host.Host.Services.GetRequiredService<IThemeSourceProvider>().SourcesAsync(Ct)).Select(s => s.Name));
        Assert.Equal(
            [
                (id + ":anthems", (string?)null, ThemeState.Downloaded, ThemeFiles.DownloadNameFor(id + ":anthems", new Uri(Base + "series-1399.de.mp3"), "audio/mpeg")!),
                ("snugshelf.video:tvthemes", null, ThemeState.Downloaded, "121361.mp3"),
            ],
            await RowsAsync(host, show));
        var user = await GermanUserAsync(host, ownLanguage: false);
        Assert.Equal(TvThemes, await PlayAsync(host, show, user));

        // A row still stored under the name of the built-in source keeps that rank until its next refresh.
        await using (var context = await host.ContextAsync())
            await context.ItemThemes.Where(t => t.SourceName == "snugshelf.video:tvthemes").ExecuteUpdateAsync(s => s.SetProperty(t => t.SourceName, "snugshelf:tvthemes"), Ct);
        Assert.Equal(TvThemes, await PlayAsync(host, show, user));
    }

    private static async Task InstallThrowawayAsync(TestDatabase db, string id, Type entry, string source)
    {
        var addon = new AddonFixture(AppContext.BaseDirectory, id, "1.0.0");
        var folder = AddonFixtures.Folder(db, addon);
        Directory.CreateDirectory(folder);
        File.Copy(typeof(ThemeSourceTests).Assembly.Location, Path.Combine(folder, "Snugshelf.IntegrationTests.dll"));
        await File.WriteAllTextAsync(Path.Combine(folder, "addon.json"), new JsonObject
        {
            ["id"] = id,
            ["version"] = "1.0.0",
            ["contract"] = ">=1.1 <2",
            ["entry"] = new JsonObject { ["assembly"] = "Snugshelf.IntegrationTests.dll", ["type"] = entry.FullName },
            ["license"] = "MIT",
            ["names"] = new JsonObject { ["en"] = "Theme source" },
            ["contributes"] = new JsonObject { ["themeSources"] = new JsonArray(source) },
        }.ToJsonString(), Ct);
        await AddonFixtures.AddStateAsync(db, id, "1.0.0");
    }
}

/// <summary>A theme source for shows without a language, like tvthemes.</summary>
public sealed class AnthemsAddon : IAddon
{
    public void Configure(IAddonBuilder builder) => builder.AddThemeSource<Anthems>("anthems");

    public sealed class Anthems : IThemeSource
    {
        public Task<IReadOnlyList<ThemeCandidate>> FindAsync(ThemeQuery query, CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyList<ThemeCandidate>>([new ThemeCandidate(new Uri("https://themes.example.org/full/series-1399.de.mp3"), null, "audio/mpeg")]);
    }
}

public sealed class LongThemeSourceAddon : IAddon
{
    public void Configure(IAddonBuilder builder) => builder.AddThemeSource<LongThemeSource>(new string('t', 64));
}

public sealed class LongThemeSource : IThemeSource
{
    public Task<IReadOnlyList<ThemeCandidate>> FindAsync(ThemeQuery query, CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlyList<ThemeCandidate>>([new ThemeCandidate(new Uri("https://themes.example.org/full/movie-603.de.mp3"), "de", "audio/mpeg")]);
}
