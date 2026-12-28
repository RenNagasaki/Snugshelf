using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Snugshelf.Core.Data;
using Snugshelf.Core.Jobs;
using Snugshelf.Core.Entities;
using Snugshelf.IntegrationTests.Browse;
using Snugshelf.IntegrationTests.Database;
using Snugshelf.IntegrationTests.Postgres;
using Snugshelf.LibraryTypes.Video;
using Snugshelf.Metadata.Items;
using Snugshelf.Metadata.Themes;
using Snugshelf.Server.Api;
using Snugshelf.Server.Settings;
using Snugshelf.Server.Users;

namespace Snugshelf.IntegrationTests.Metadata;

/// <summary>
/// Hintergrund, Titelmusik und ihre Einstellungen (D125): Server-Einstellungen samt Prüfung, <c>/playback/presentation</c>,
/// eigene Einstellung <c>themeMusic</c>, lokale Titelmusik mit Range und Sichtbarkeit, Download mit gemerktem Fehlschlag.
/// </summary>
public sealed class ThemeTests(PostgresFixture postgres)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static readonly byte[] Tune = [0x49, 0x44, 0x33, 0x04, 0x00, 0x00, 0x00, 0x00, 0x00, 0x0A];

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Server_settings_keep_theme_values_and_reject_invalid_ones(DatabaseKind kind)
    {
        await using var host = await ItemHost.StartAsync(kind, postgres, s => FakeProviders.Use(s, new FakeWeb()));
        var library = await host.CreateLibraryAsync("Movies", ItemHost.Movies, host.Folder("movies"));
        var user = await host.AddUserAsync();

        var initial = await host.ReadAsync<ServerSettingsView>(await host.SendAsync(HttpMethod.Get, "/server-settings"));
        Assert.Equal((true, true, 50, false), (initial.BackdropEnabled, initial.ThemeMusicEnabled, initial.ThemeVolume, initial.ThemeDownload));
        Assert.Empty(initial.FeaturedLibraryIds);
        Assert.Equal(new PresentationSettings(true, true, 50),
            await host.ReadAsync<PresentationSettings>(await host.SendAsync(HttpMethod.Get, "/playback/presentation", userId: user)));

        var saved = await host.ReadAsync<ServerSettingsView>(await host.SendAsync(HttpMethod.Put, "/server-settings", new
        {
            metadataLanguage = "en-US", backdropEnabled = false, themeMusicEnabled = false, themeVolume = 100, themeDownload = true,
            featuredLibraryIds = new[] { library.Id, library.Id },
        }));
        Assert.Equal((false, false, 100, true), (saved.BackdropEnabled, saved.ThemeMusicEnabled, saved.ThemeVolume, saved.ThemeDownload));
        Assert.Equal([library.Id], saved.FeaturedLibraryIds);
        Assert.Equal(new PresentationSettings(false, false, 100),
            await host.ReadAsync<PresentationSettings>(await host.SendAsync(HttpMethod.Get, "/playback/presentation", userId: user)));

        // Ohne die Felder aus D125 bleibt der Stand (ältere Clients).
        var kept = await host.ReadAsync<ServerSettingsView>(await host.SendAsync(HttpMethod.Put, "/server-settings", new { metadataLanguage = "de" }));
        Assert.Equal((false, false, 100, true, "de"), (kept.BackdropEnabled, kept.ThemeMusicEnabled, kept.ThemeVolume, kept.ThemeDownload, kept.MetadataLanguage));
        Assert.Equal([library.Id], kept.FeaturedLibraryIds);

        foreach (var invalid in new object[]
                 {
                     new { metadataLanguage = "en-US", themeVolume = 101 },
                     new { metadataLanguage = "en-US", themeVolume = -1 },
                     new { metadataLanguage = "en-US", featuredLibraryIds = new[] { Guid.CreateVersion7() } },
                 })
        {
            var response = await host.SendAsync(HttpMethod.Put, "/server-settings", invalid);
            Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
            Assert.Equal("request.invalid", await ItemHost.CodeAsync(response));
        }
        var unchanged = await host.ReadAsync<ServerSettingsView>(await host.SendAsync(HttpMethod.Get, "/server-settings"));
        Assert.Equal(100, unchanged.ThemeVolume);
        Assert.Equal([library.Id], unchanged.FeaturedLibraryIds);
        Assert.Equal(HttpStatusCode.Unauthorized, (await host.Client.GetAsync("/api/v1/playback/presentation", Ct)).StatusCode);

        // Eine gelöschte Bibliothek fällt aus der Liste, ein erneutes Speichern scheitert also nicht an ihr.
        await using (var context = await host.ContextAsync())
            await context.Libraries.Where(l => l.Id == library.Id).ExecuteDeleteAsync(Ct);
        Assert.Empty((await host.ReadAsync<ServerSettingsView>(await host.SendAsync(HttpMethod.Get, "/server-settings"))).FeaturedLibraryIds);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Own_theme_music_preference_round_trips_and_stays_when_left_out(DatabaseKind kind)
    {
        await using var host = await ItemHost.StartAsync(kind, postgres);
        var user = await host.AddUserAsync();
        async Task<bool?> ThemeMusicAsync(HttpResponseMessage response) =>
            JsonDocument.Parse(await response.Content.ReadAsStringAsync(Ct)).RootElement.GetProperty("themeMusic").GetBoolean();

        Assert.True(await ThemeMusicAsync(await host.SendAsync(HttpMethod.Get, "/users/me", userId: user)));
        Assert.False(await ThemeMusicAsync(await host.SendAsync(HttpMethod.Put, "/users/me", new { themeMusic = false }, userId: user)));
        Assert.False(await ThemeMusicAsync(await host.SendAsync(HttpMethod.Get, "/users/me", userId: user)));
        Assert.False(await ThemeMusicAsync(await host.SendAsync(HttpMethod.Put, "/users/me", new { playbackPrefs = new { } }, userId: user)));
        Assert.True(await ThemeMusicAsync(await host.SendAsync(HttpMethod.Put, "/users/me", new { themeMusic = true }, userId: user)));
        // Die Admin-Liste trägt die Einstellung nicht.
        var listed = JsonDocument.Parse(await (await host.SendAsync(HttpMethod.Get, $"/users/{user}")).Content.ReadAsStringAsync(Ct)).RootElement;
        Assert.Equal(JsonValueKind.Null, listed.GetProperty("themeMusic").ValueKind);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Local_theme_is_served_with_ranges_to_users_who_see_the_item(DatabaseKind kind)
    {
        await using var host = await ItemHost.StartAsync(kind, postgres, s => FakeProviders.Use(s, new FakeWeb(), withTmdb: false));
        var root = host.Folder("movies");
        var library = await host.CreateLibraryAsync("Movies", ItemHost.Movies, root);
        var folder = Path.Combine(root, "Heat (1995)");
        Directory.CreateDirectory(folder);
        await File.WriteAllBytesAsync(Path.Combine(folder, "Theme.MP3"), Tune, Ct);
        var movie = await host.AddItemAsync(library.Id, VideoKinds.Movie, "Heat", file: Path.Combine(folder, "Heat.mkv"));
        await host.RefreshItemAsync(movie.Id);
        var viewer = await BrowseSeed.UserAsync(host, library.Id);
        var stranger = await host.AddUserAsync();

        var view = await host.ReadAsync<ItemView>(await host.SendAsync(HttpMethod.Get, $"/items/{movie.Id}", userId: viewer));
        Assert.StartsWith($"api/v1/items/{movie.Id}/theme?st=", view.ThemeUrl, StringComparison.Ordinal);

        using var request = new HttpRequestMessage(HttpMethod.Get, "/" + view.ThemeUrl);
        request.Headers.Range = new RangeHeaderValue(2, 5);
        var partial = await host.Client.SendAsync(request, Ct);
        Assert.Equal(HttpStatusCode.PartialContent, partial.StatusCode);
        Assert.Equal("audio/mpeg", partial.Content.Headers.ContentType?.MediaType);
        Assert.Equal(Tune[2..6], await partial.Content.ReadAsByteArrayAsync(Ct));
        var whole = await host.Client.GetAsync("/" + view.ThemeUrl, Ct);
        Assert.Equal(Tune, await whole.Content.ReadAsByteArrayAsync(Ct));

        // Ohne Zugriff auf die Bibliothek: wie bei Bildern 404, ein Token für ein anderes Item gilt nicht.
        var themes = host.Host.Services.GetRequiredService<ThemeService>();
        var foreign = await host.Client.GetAsync("/" + themes.UrlFor(stranger, 0, movie.Id), Ct);
        Assert.Equal(HttpStatusCode.NotFound, foreign.StatusCode);
        Assert.Equal(ThemeService.NotFoundCode, await ItemHost.CodeAsync(foreign));
        var wrongItem = await host.Client.GetAsync("/" + view.ThemeUrl!.Replace(movie.Id.ToString(), Guid.CreateVersion7().ToString(), StringComparison.Ordinal), Ct);
        Assert.Equal(HttpStatusCode.Unauthorized, wrongItem.StatusCode);

        // Serverweit aus: kein themeUrl, alte URLs liefern nichts mehr.
        await host.ReadAsync<ServerSettingsView>(await host.SendAsync(HttpMethod.Put, "/server-settings", new { metadataLanguage = "en-US", themeMusicEnabled = false }));
        Assert.Null((await host.ReadAsync<ItemView>(await host.SendAsync(HttpMethod.Get, $"/items/{movie.Id}", userId: viewer))).ThemeUrl);
        Assert.Equal(HttpStatusCode.NotFound, (await host.Client.GetAsync("/" + view.ThemeUrl, Ct)).StatusCode);

        // Datei weg: der nächste Refresh vergisst sie.
        await host.SendAsync(HttpMethod.Put, "/server-settings", new { metadataLanguage = "en-US", themeMusicEnabled = true });
        File.Delete(Path.Combine(folder, "Theme.MP3"));
        await host.RefreshItemAsync(movie.Id);
        Assert.Null((await host.ReadAsync<ItemView>(await host.SendAsync(HttpMethod.Get, $"/items/{movie.Id}"))).ThemeUrl);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Show_theme_is_downloaded_once_a_miss_is_retried_only_on_an_explicit_refresh(DatabaseKind kind)
    {
        var web = new FakeWeb().Bytes("/121361.mp3", System.Text.Encoding.UTF8.GetBytes("<html/>"), "text/html");
        var themeRequests = 0;
        web.OnRequest = request =>
        {
            if (request.RequestUri!.AbsolutePath == "/121361.mp3")
                Interlocked.Increment(ref themeRequests);
            return Task.CompletedTask;
        };
        await using var host = await ItemHost.StartAsync(kind, postgres, s => FakeProviders.Use(s, web, withTmdb: false));
        var (library, show, season, episode) = await ShowAsync(host);
        await host.ReadAsync<ServerSettingsView>(await host.SendAsync(HttpMethod.Put, "/server-settings", new { metadataLanguage = "en-US", themeDownload = true }));
        async Task<(ThemeState?, string?, int)> ThemeAndRequestsAsync()
        {
            var (source, path) = await ThemeAsync(host, show.Id);
            return (source, path, themeRequests);
        }

        await host.RefreshItemAsync(show.Id);
        Assert.Equal(((ThemeState?)ThemeState.Missing, "121361.mp3", 1), await ThemeAndRequestsAsync());
        Assert.Null((await host.ReadAsync<ItemView>(await host.SendAsync(HttpMethod.Get, $"/items/{show.Id}"))).ThemeUrl);

        // Jetzt gäbe es die Datei, ein Refresh der Bibliothek fragt aber nicht erneut.
        web.Bytes("/121361.mp3", Tune, "audio/mpeg");
        var accepted = await host.ReadAsync<JobAccepted>(await host.SendAsync(HttpMethod.Post, $"/libraries/{library.Id}/refresh"), HttpStatusCode.Accepted);
        await host.WaitForJobAsync(accepted.JobId);
        Assert.Equal(((ThemeState?)ThemeState.Missing, "121361.mp3", 1), await ThemeAndRequestsAsync());

        await host.RefreshItemAsync(show.Id);
        Assert.Equal(((ThemeState?)ThemeState.Downloaded, "121361.mp3", 2), await ThemeAndRequestsAsync());
        var cached = host.Host.Services.GetRequiredService<ThemeFiles>().DownloadPath("121361.mp3");
        Assert.Equal(Tune, await File.ReadAllBytesAsync(cached, Ct));

        // Staffel und Episode tragen die Titelmusik der Serie.
        var showUrl = (await host.ReadAsync<ItemView>(await host.SendAsync(HttpMethod.Get, $"/items/{show.Id}"))).ThemeUrl;
        Assert.StartsWith($"api/v1/items/{show.Id}/theme?st=", showUrl, StringComparison.Ordinal);
        foreach (var child in new[] { season.Id, episode.Id })
            Assert.Equal(showUrl, (await host.ReadAsync<ItemView>(await host.SendAsync(HttpMethod.Get, $"/items/{child}"))).ThemeUrl);
        Assert.Equal(Tune, await (await host.Client.GetAsync("/" + showUrl, Ct)).Content.ReadAsByteArrayAsync(Ct));

        // Vorhanden: auch ein ausdrücklicher Refresh lädt nicht neu.
        await host.RefreshItemAsync(show.Id);
        Assert.Equal(2, themeRequests);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Local_theme_of_a_show_wins_over_the_download(DatabaseKind kind)
    {
        var web = new FakeWeb().Bytes("/121361.mp3", [1, 2, 3], "audio/mpeg");
        await using var host = await ItemHost.StartAsync(kind, postgres, s => FakeProviders.Use(s, web, withTmdb: false));
        var (_, show, _, episode) = await ShowAsync(host);
        await File.WriteAllBytesAsync(Path.Combine(host.Folder("shows"), "Game of Thrones (2011)", "theme.ogg"), Tune, Ct);
        await host.ReadAsync<ServerSettingsView>(await host.SendAsync(HttpMethod.Put, "/server-settings", new { metadataLanguage = "en-US", themeDownload = true }));

        await host.RefreshItemAsync(show.Id);
        Assert.Equal(ThemeState.Local, (await ThemeAsync(host, show.Id)).Item1);
        Assert.Equal(0, web.Calls);
        var url = (await host.ReadAsync<ItemView>(await host.SendAsync(HttpMethod.Get, $"/items/{episode.Id}"))).ThemeUrl;
        var response = await host.Client.GetAsync("/" + url, Ct);
        Assert.Equal("audio/ogg", response.Content.Headers.ContentType?.MediaType);
        Assert.Equal(Tune, await response.Content.ReadAsByteArrayAsync(Ct));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Movie_theme_comes_from_the_collection_folder_but_never_from_the_library_root(DatabaseKind kind)
    {
        await using var host = await ItemHost.StartAsync(kind, postgres, s => FakeProviders.Use(s, new FakeWeb(), withTmdb: false));
        var root = host.Folder("movies");
        var library = await host.CreateLibraryAsync("Movies", ItemHost.Movies, root);
        var collection = Path.Combine(root, "Pirates Collection");
        Directory.CreateDirectory(Path.Combine(collection, "Pirates (2003)"));
        Directory.CreateDirectory(Path.Combine(root, "Heat (1995)"));
        var collectionTheme = Path.Combine(collection, "theme.mp3");
        await File.WriteAllBytesAsync(collectionTheme, Tune, Ct);
        await File.WriteAllBytesAsync(Path.Combine(root, "theme.mp3"), Tune, Ct);
        var pirates = await host.AddItemAsync(library.Id, VideoKinds.Movie, "Pirates",
            file: Path.Combine(collection, "Pirates (2003)", "Pirates (2003).mkv"), folderId: library.Folders[0].Id);
        var heat = await host.AddItemAsync(library.Id, VideoKinds.Movie, "Heat",
            file: Path.Combine(root, "Heat (1995)", "Heat (1995).mkv"), folderId: library.Folders[0].Id);

        await host.RefreshItemAsync(pirates.Id);
        await host.RefreshItemAsync(heat.Id);

        Assert.Equal(((ThemeState?)ThemeState.Local, collectionTheme), await ThemeAsync(host, pirates.Id));
        Assert.Equal(((ThemeState?)null, (string?)null), await ThemeAsync(host, heat.Id));
        Assert.StartsWith($"api/v1/items/{pirates.Id}/theme?st=",
            (await host.ReadAsync<ItemView>(await host.SendAsync(HttpMethod.Get, $"/items/{pirates.Id}"))).ThemeUrl, StringComparison.Ordinal);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task The_scan_re_applies_only_the_themes_of_movies_whose_theme_files_changed(DatabaseKind kind)
    {
        await using var h = await Scanning.ScanHarness.StartAsync(kind, postgres);
        var events = new System.Collections.Concurrent.ConcurrentQueue<Snugshelf.Core.Events.ThemeFilesChanged>();
        using var subscription = h.Host.Services.GetRequiredService<Snugshelf.Core.Events.IEventBus>()
            .Subscribe<Snugshelf.Core.Events.ThemeFilesChanged>(events.Enqueue);
        var root = h.Folder("movies");
        var collection = Path.Combine(root, "Pirates Collection");
        var piratesFile = Scanning.ScanHarness.Write(collection, "Pirates (2003)/Pirates (2003).mkv");
        var chestFile = Scanning.ScanHarness.Write(collection, "Dead Mans Chest (2006)/Dead Mans Chest (2006).mkv");
        var heatFile = Scanning.ScanHarness.Write(root, "Heat (1995)/Heat (1995).mkv");
        var library = await h.CreateLibraryAsync(VideoTypeNames.Movies, root);
        await h.ScanAsync(library.Id);
        await WaitForRefreshesAsync(h);
        var (pirates, chest, heat) = (await MovieOfAsync(h, piratesFile), await MovieOfAsync(h, chestFile), await MovieOfAsync(h, heatFile));
        var refreshJobs = await RefreshJobCountAsync(h);
        Assert.Empty(events);

        // A new collection theme reaches both movies of the collection, the one in the root reaches nobody.
        var collectionTheme = Path.Combine(collection, "theme.mp3");
        await File.WriteAllBytesAsync(collectionTheme, Tune, Ct);
        await File.WriteAllBytesAsync(Path.Combine(root, "theme.mp3"), Tune, Ct);
        await h.ScanAsync(library.Id);
        var added = Assert.Single(events);
        Assert.Equal(library.Id, added.LibraryId);
        Assert.Equal(new[] { pirates, chest }.Order(), added.ItemIds.Order());
        await WaitForThemeAsync(h, pirates, collectionTheme);
        await WaitForThemeAsync(h, chest, collectionTheme);
        Assert.Null((await StoredThemeAsync(h, heat)).Path);
        Assert.Equal(refreshJobs, await RefreshJobCountAsync(h));

        // A partial scan of one movie folder touches only that movie.
        var chestUpdated = (await StoredThemeAsync(h, chest)).UpdatedAt;
        var heatTheme = Path.Combine(root, "Heat (1995)", "theme.ogg");
        await File.WriteAllBytesAsync(heatTheme, Tune, Ct);
        await h.ScanAsync(library.Id, Path.Combine(root, "Heat (1995)"));
        Assert.Equal(2, events.Count);
        Assert.Equal([heat], events.Last().ItemIds);
        await WaitForThemeAsync(h, heat, heatTheme);
        Assert.Equal(chestUpdated, (await StoredThemeAsync(h, chest)).UpdatedAt);

        // Nothing changed: no event.
        await h.ScanAsync(library.Id);
        Assert.Equal(2, events.Count);

        // Deleting the collection theme clears it on both movies.
        File.Delete(collectionTheme);
        await h.ScanAsync(library.Id);
        Assert.Equal(3, events.Count);
        Assert.Equal(new[] { pirates, chest }.Order(), events.Last().ItemIds.Order());
        await WaitForThemeAsync(h, pirates, null);
        await WaitForThemeAsync(h, chest, null);
        Assert.Equal(heatTheme, (await StoredThemeAsync(h, heat)).Path);
        Assert.Equal(refreshJobs, await RefreshJobCountAsync(h));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Local_theme_files_give_one_row_per_language_and_the_scan_sees_an_added_language(DatabaseKind kind)
    {
        await using var h = await Scanning.ScanHarness.StartAsync(kind, postgres);
        var events = new System.Collections.Concurrent.ConcurrentQueue<Snugshelf.Core.Events.ThemeFilesChanged>();
        using var subscription = h.Host.Services.GetRequiredService<Snugshelf.Core.Events.IEventBus>()
            .Subscribe<Snugshelf.Core.Events.ThemeFilesChanged>(events.Enqueue);
        var root = h.Folder("movies");
        var file = Scanning.ScanHarness.Write(root, "Heat (1995)/Heat (1995).mkv");
        var folder = Path.Combine(root, "Heat (1995)");
        var plain = Path.Combine(folder, "theme.mp3");
        await File.WriteAllBytesAsync(plain, Tune, Ct);
        await File.WriteAllBytesAsync(Path.Combine(folder, "theme.deu.mp3"), Tune, Ct);
        await File.WriteAllBytesAsync(Path.Combine(folder, "theme.xx.mp3"), Tune, Ct);
        var library = await h.CreateLibraryAsync(VideoTypeNames.Movies, root);
        await h.ScanAsync(library.Id);
        await WaitForRefreshesAsync(h);
        var heat = await MovieOfAsync(h, file);
        Assert.Equal([((string?)null, plain, (long?)Tune.Length)], await LocalRowsAsync(h, heat));
        Assert.Empty(events);

        var german = Path.Combine(folder, "theme.de.mp3");
        await File.WriteAllBytesAsync(german, [.. Tune, 1, 2], Ct);
        await h.ScanAsync(library.Id);

        Assert.Equal([heat], Assert.Single(events).ItemIds);
        await WaitForLocalRowsAsync(h, heat, [(null, plain, Tune.Length), ("de", german, Tune.Length + 2)]);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task A_local_language_row_suppresses_downloads_of_that_language_and_download_off_removes_downloaded_rows(DatabaseKind kind)
    {
        var web = new FakeWeb().Bytes("/121361.mp3", Tune, "audio/mpeg");
        await using var host = await ItemHost.StartAsync(kind, postgres, s => FakeProviders.Use(s, web, withTmdb: false));
        var (_, show, _, _) = await ShowAsync(host);
        var showFolder = Path.Combine(host.Folder("shows"), "Game of Thrones (2011)");
        var german = Path.Combine(showFolder, "theme.de.mp3");
        await File.WriteAllBytesAsync(german, Tune, Ct);
        await host.ReadAsync<ServerSettingsView>(await host.SendAsync(HttpMethod.Put, "/server-settings", new { metadataLanguage = "en-US", themeDownload = true }));

        await host.RefreshItemAsync(show.Id);
        Assert.Equal(
            [(ItemTheme.LocalSourceName, "de", ThemeState.Local, german), (ItemTheme.TvThemesSourceName, (string?)null, ThemeState.Downloaded, "121361.mp3")],
            await RowsAsync(host, show.Id));
        Assert.Equal(1, web.Calls);

        // A local file without language suppresses the language-less tvthemes download.
        var plain = Path.Combine(showFolder, "theme.mp3");
        await File.WriteAllBytesAsync(plain, Tune, Ct);
        await host.RefreshItemAsync(show.Id);
        Assert.Equal(
            [(ItemTheme.LocalSourceName, (string?)null, ThemeState.Local, plain), (ItemTheme.LocalSourceName, "de", ThemeState.Local, german)],
            await RowsAsync(host, show.Id));

        // Gone again: the cached download comes back without a request.
        File.Delete(plain);
        await host.RefreshItemAsync(show.Id);
        Assert.Equal(
            [(ItemTheme.LocalSourceName, "de", ThemeState.Local, german), (ItemTheme.TvThemesSourceName, (string?)null, ThemeState.Downloaded, "121361.mp3")],
            await RowsAsync(host, show.Id));
        Assert.Equal(1, web.Calls);

        await host.ReadAsync<ServerSettingsView>(await host.SendAsync(HttpMethod.Put, "/server-settings", new { metadataLanguage = "en-US", themeDownload = false }));
        await host.RefreshItemAsync(show.Id);
        Assert.Equal([(ItemTheme.LocalSourceName, "de", ThemeState.Local, german)], await RowsAsync(host, show.Id));
        Assert.Equal(1, web.Calls);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task The_route_serves_the_variant_each_user_selects_and_v_follows_the_option_and_the_file(DatabaseKind kind)
    {
        await using var host = await ItemHost.StartAsync(kind, postgres, s => FakeProviders.Use(s, new FakeWeb(), withTmdb: false));
        var root = host.Folder("movies");
        var library = await host.CreateLibraryAsync("Movies", ItemHost.Movies, root);
        var folder = Path.Combine(root, "Ranma (1989)");
        Directory.CreateDirectory(folder);
        byte[] japanese = [.. Tune, 0x01], plain = [.. Tune, 0x02, 0x02], german = [.. Tune, 0x03, 0x03, 0x03];
        await File.WriteAllBytesAsync(Path.Combine(folder, "theme.ja.mp3"), japanese, Ct);
        await File.WriteAllBytesAsync(Path.Combine(folder, "theme.mp3"), plain, Ct);
        await File.WriteAllBytesAsync(Path.Combine(folder, "theme.de.ogg"), german, Ct);
        var movie = await host.AddItemAsync(library.Id, VideoKinds.Movie, "Ranma", file: Path.Combine(folder, "Ranma.mkv"));
        await using (var context = await host.ContextAsync())
            await context.Items.Where(i => i.Id == movie.Id).ExecuteUpdateAsync(s => s.SetProperty(i => i.OriginalLanguage, "ja"), Ct);
        await host.RefreshItemAsync(movie.Id);
        var deUser = await BrowseSeed.UserAsync(host, library.Id);
        var enUser = await BrowseSeed.UserAsync(host, library.Id);
        Assert.Equal(HttpStatusCode.OK, (await host.SendAsync(HttpMethod.Put, "/users/me/language", new { language = "de" }, deUser)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await host.SendAsync(HttpMethod.Put, "/users/me/language", new { language = "en" }, enUser)).StatusCode);
        async Task<string> UrlAsync(Guid user) =>
            (await host.ReadAsync<ItemView>(await host.SendAsync(HttpMethod.Get, $"/items/{movie.Id}", userId: user))).ThemeUrl!;
        async Task<byte[]> PlayAsync(string url) => await (await host.Client.GetAsync("/" + url, Ct)).Content.ReadAsByteArrayAsync(Ct);
        async Task<string> VersionOfAsync(string? language)
        {
            await using var context = await host.ContextAsync();
            var row = await context.ItemThemes.AsNoTracking().SingleAsync(t => t.ItemId == movie.Id && t.Language == language, Ct);
            return row.Id.ToString("N") + "-" + row.UpdatedAt.ToUnixTimeMilliseconds();
        }

        // Option off: the original language first, for both users.
        var offUrl = await UrlAsync(deUser);
        Assert.EndsWith("&v=" + await VersionOfAsync("ja"), offUrl, StringComparison.Ordinal);
        Assert.Equal(japanese, await PlayAsync(offUrl));
        Assert.Equal(japanese, await PlayAsync(await UrlAsync(enUser)));

        // Option on: the German user hears German, the old URL too (selected at request time); English has no variant.
        Assert.Equal(new ThemeLanguageView(true), await host.ReadAsync<ThemeLanguageView>(
            await host.SendAsync(HttpMethod.Put, "/users/me/theme-language", new { ownLanguage = true }, deUser)));
        Assert.Equal(HttpStatusCode.OK, (await host.SendAsync(HttpMethod.Put, "/users/me/theme-language", new { ownLanguage = true }, enUser)).StatusCode);
        var onUrl = await UrlAsync(deUser);
        Assert.EndsWith("&v=" + await VersionOfAsync("de"), onUrl, StringComparison.Ordinal);
        Assert.NotEqual(offUrl, onUrl);
        Assert.Equal(german, await PlayAsync(onUrl));
        Assert.Equal(german, await PlayAsync(offUrl));
        Assert.Equal(japanese, await PlayAsync(await UrlAsync(enUser)));
        using var request = new HttpRequestMessage(HttpMethod.Get, "/" + onUrl);
        request.Headers.Range = new RangeHeaderValue(1, 3);
        var partial = await host.Client.SendAsync(request, Ct);
        Assert.Equal(HttpStatusCode.PartialContent, partial.StatusCode);
        Assert.Equal("audio/ogg", partial.Content.Headers.ContentType?.MediaType);
        Assert.Equal(german[1..4], await partial.Content.ReadAsByteArrayAsync(Ct));

        // A changed local file changes v.
        byte[] changed = [.. german, 0x04];
        await File.WriteAllBytesAsync(Path.Combine(folder, "theme.de.ogg"), changed, Ct);
        await host.RefreshItemAsync(movie.Id);
        var changedUrl = await UrlAsync(deUser);
        Assert.NotEqual(onUrl, changedUrl);
        Assert.EndsWith("&v=" + await VersionOfAsync("de"), changedUrl, StringComparison.Ordinal);
        Assert.Equal(changed, await PlayAsync(changedUrl));

        // Theme music off on the server: no URL, the route answers 404.
        await host.ReadAsync<ServerSettingsView>(await host.SendAsync(HttpMethod.Put, "/server-settings", new { metadataLanguage = "en-US", themeMusicEnabled = false }));
        Assert.Null((await host.ReadAsync<ItemView>(await host.SendAsync(HttpMethod.Get, $"/items/{movie.Id}", userId: deUser))).ThemeUrl);
        var off = await host.Client.GetAsync("/" + changedUrl, Ct);
        Assert.Equal(HttpStatusCode.NotFound, off.StatusCode);
        Assert.Equal(ThemeService.NotFoundCode, await ItemHost.CodeAsync(off));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task A_refresh_moves_a_downloaded_row_of_the_once_built_in_tvthemes_to_the_addon_source_without_a_request(DatabaseKind kind)
    {
        var web = new FakeWeb().Bytes("/121361.mp3", Tune, "audio/mpeg");
        await using var host = await ItemHost.StartAsync(kind, postgres, s => FakeProviders.Use(s, web, withTmdb: false));
        var (_, show, _, _) = await ShowAsync(host);
        await host.ReadAsync<ServerSettingsView>(await host.SendAsync(HttpMethod.Put, "/server-settings", new { metadataLanguage = "en-US", themeDownload = true }));
        var files = host.Host.Services.GetRequiredService<ThemeFiles>();
        Directory.CreateDirectory(files.Root);
        await File.WriteAllBytesAsync(files.DownloadPath("121361.mp3"), Tune, Ct);
        var stored = await StoreThemesAsync(host, OldRow(show.Id, ThemeState.Downloaded, Tune.Length));
        var url = (await host.ReadAsync<ItemView>(await host.SendAsync(HttpMethod.Get, $"/items/{show.Id}"))).ThemeUrl;
        Assert.Equal(Tune, await (await host.Client.GetAsync("/" + url, Ct)).Content.ReadAsByteArrayAsync(Ct));

        await host.RefreshItemAsync(show.Id);

        Assert.Equal([(stored[0], "snugshelf.video:tvthemes", ThemeState.Downloaded, "121361.mp3", (long?)Tune.Length, OldRowTime)], await StoredThemesAsync(host, show.Id));
        Assert.Equal(0, web.Calls);
        var version = (string? u) => u![u!.IndexOf("&v=", StringComparison.Ordinal)..];
        Assert.Equal(version(url), version((await host.ReadAsync<ItemView>(await host.SendAsync(HttpMethod.Get, $"/items/{show.Id}"))).ThemeUrl));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task A_library_refresh_keeps_the_remembered_miss_of_the_once_built_in_tvthemes_without_a_request(DatabaseKind kind)
    {
        var web = new FakeWeb().Bytes("/121361.mp3", Tune, "audio/mpeg");
        await using var host = await ItemHost.StartAsync(kind, postgres, s => FakeProviders.Use(s, web, withTmdb: false));
        var (library, show, _, _) = await ShowAsync(host);
        await host.ReadAsync<ServerSettingsView>(await host.SendAsync(HttpMethod.Put, "/server-settings", new { metadataLanguage = "en-US", themeDownload = true }));
        var stored = await StoreThemesAsync(host, OldRow(show.Id, ThemeState.Missing, null));

        await RefreshLibraryAsync(host, library.Id);

        Assert.Equal([(stored[0], "snugshelf.video:tvthemes", ThemeState.Missing, "121361.mp3", (long?)null, OldRowTime)], await StoredThemesAsync(host, show.Id));
        Assert.Equal(0, web.Calls);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task An_old_tvthemes_row_beside_the_row_of_the_addon_source_is_removed(DatabaseKind kind)
    {
        await using var host = await ItemHost.StartAsync(kind, postgres, s => FakeProviders.Use(s, new FakeWeb(), withTmdb: false));
        var (library, show, _, _) = await ShowAsync(host);
        await host.ReadAsync<ServerSettingsView>(await host.SendAsync(HttpMethod.Put, "/server-settings", new { metadataLanguage = "en-US", themeDownload = true }));
        var present = OldRow(show.Id, ThemeState.Missing, null);
        present.SourceName = "snugshelf.video:tvthemes";
        var stored = await StoreThemesAsync(host, OldRow(show.Id, ThemeState.Missing, null), present);

        await RefreshLibraryAsync(host, library.Id);

        Assert.Equal([(stored[1], "snugshelf.video:tvthemes", ThemeState.Missing, "121361.mp3", (long?)null, OldRowTime)], await StoredThemesAsync(host, show.Id));
    }

    private static readonly DateTimeOffset OldRowTime = new(2026, 12, 1, 8, 0, 0, TimeSpan.Zero);

    private static ItemTheme OldRow(Guid itemId, ThemeState state, long? size) =>
        new() { ItemId = itemId, State = state, SourceName = "snugshelf:tvthemes", Path = "121361.mp3", Size = size, UpdatedAt = OldRowTime };

    private static async Task<List<Guid>> StoreThemesAsync(ItemHost host, params ItemTheme[] rows)
    {
        await using var context = await host.ContextAsync();
        context.ItemThemes.AddRange(rows);
        await context.SaveChangesAsync(Ct);
        return [.. rows.Select(r => r.Id)];
    }

    private static async Task<List<(Guid Id, string SourceName, ThemeState State, string Path, long? Size, DateTimeOffset UpdatedAt)>> StoredThemesAsync(ItemHost host, Guid itemId)
    {
        await using var context = await host.ContextAsync();
        return [.. (await context.ItemThemes.AsNoTracking().Where(t => t.ItemId == itemId).ToListAsync(Ct)).Select(t => (t.Id, t.SourceName, t.State, t.Path, t.Size, t.UpdatedAt))];
    }

    private static async Task RefreshLibraryAsync(ItemHost host, Guid libraryId)
    {
        var accepted = await host.ReadAsync<JobAccepted>(await host.SendAsync(HttpMethod.Post, $"/libraries/{libraryId}/refresh"), HttpStatusCode.Accepted);
        await host.WaitForJobAsync(accepted.JobId);
    }

    private static async Task<List<(string? Language, string Path, long? Size)>> LocalRowsAsync(Scanning.ScanHarness h, Guid itemId)
    {
        await using var context = await h.ContextAsync();
        return [.. (await context.ItemThemes.AsNoTracking().Where(t => t.ItemId == itemId && t.SourceName == ItemTheme.LocalSourceName).ToListAsync(Ct))
            .OrderBy(t => t.Language is not null).ThenBy(t => t.Language, StringComparer.Ordinal).Select(t => (t.Language, t.Path, t.Size))];
    }

    private static async Task WaitForLocalRowsAsync(Scanning.ScanHarness h, Guid itemId, List<(string? Language, string Path, long? Size)> expected)
    {
        var deadline = DateTime.UtcNow + ItemHost.Wait;
        while (!(await LocalRowsAsync(h, itemId)).SequenceEqual(expected))
        {
            if (DateTime.UtcNow > deadline)
                Assert.Equal(expected, await LocalRowsAsync(h, itemId));
            await Task.Delay(20, Ct);
        }
    }

    private static async Task<List<(string SourceName, string? Language, ThemeState State, string Path)>> RowsAsync(ItemHost host, Guid itemId)
    {
        await using var context = await host.ContextAsync();
        return [.. (await context.ItemThemes.AsNoTracking().Where(t => t.ItemId == itemId).ToListAsync(Ct))
            .OrderBy(t => t.SourceName, StringComparer.Ordinal).ThenBy(t => t.Language is not null).ThenBy(t => t.Language, StringComparer.Ordinal)
            .Select(t => (t.SourceName, t.Language, t.State, t.Path))];
    }

    private static async Task<Guid> MovieOfAsync(Scanning.ScanHarness h, string file)
    {
        await using var context = await h.ContextAsync();
        var versionId = await context.MediaFiles.AsNoTracking().Where(f => f.Path == file).Select(f => f.MediaVersionId).SingleAsync(Ct);
        return await context.MediaVersions.AsNoTracking().Where(v => v.Id == versionId).Select(v => v.ItemId).SingleAsync(Ct);
    }

    private static async Task<(string? Path, DateTimeOffset? UpdatedAt)> StoredThemeAsync(Scanning.ScanHarness h, Guid itemId)
    {
        await using var context = await h.ContextAsync();
        var row = await context.ItemThemes.AsNoTracking().SingleOrDefaultAsync(t => t.ItemId == itemId && t.Language == null, Ct);
        return (row?.Path, row?.UpdatedAt);
    }

    private static async Task<int> RefreshJobCountAsync(Scanning.ScanHarness h)
    {
        await using var context = await h.ContextAsync();
        return await context.Jobs.CountAsync(j => j.Kind == JobKinds.MetadataRefresh, Ct);
    }

    private static async Task WaitForRefreshesAsync(Scanning.ScanHarness h)
    {
        var deadline = DateTime.UtcNow + ItemHost.Wait;
        while (true)
        {
            await using var context = await h.ContextAsync();
            if (await context.Jobs.AnyAsync(j => j.Kind == JobKinds.MetadataRefresh, Ct)
                && !await context.Jobs.AnyAsync(j => j.Kind == JobKinds.MetadataRefresh && (j.State == JobState.Queued || j.State == JobState.Running), Ct))
                return;
            if (DateTime.UtcNow > deadline)
                Assert.Fail("metadata-refresh did not finish\n" + h.Host.Messages);
            await Task.Delay(20, Ct);
        }
    }

    private static async Task WaitForThemeAsync(Scanning.ScanHarness h, Guid itemId, string? expected)
    {
        var deadline = DateTime.UtcNow + ItemHost.Wait;
        while ((await StoredThemeAsync(h, itemId)).Path != expected)
        {
            if (DateTime.UtcNow > deadline)
                Assert.Fail($"Theme of {itemId} is not {expected ?? "empty"}\n{h.Host.Messages}");
            await Task.Delay(20, Ct);
        }
    }

    private static async Task<(ThemeState?, string?)> ThemeAsync(ItemHost host, Guid itemId)
    {
        await using var context = await host.ContextAsync();
        var rows = await context.ItemThemes.AsNoTracking().Where(t => t.ItemId == itemId).ToListAsync(Ct);
        Assert.True(rows.Count <= 1, $"Expected at most one theme row, found {rows.Count}");
        return (rows.SingleOrDefault()?.State, rows.SingleOrDefault()?.Path);
    }

    private static async Task<(Snugshelf.Server.Libraries.LibraryView Library, Item Show, Item Season, Item Episode)> ShowAsync(ItemHost host)
    {
        var root = host.Folder("shows");
        var library = await host.CreateLibraryAsync("Shows", ItemHost.Shows, root);
        var showFolder = Path.Combine(root, "Game of Thrones (2011)");
        var seasonFolder = Path.Combine(showFolder, "Season 01");
        Directory.CreateDirectory(seasonFolder);
        await File.WriteAllTextAsync(Path.Combine(showFolder, "tvshow.nfo"),
            """<tvshow><title>Game of Thrones</title><uniqueid type="tvdb">121361</uniqueid></tvshow>""", Ct);
        var show = await host.AddItemAsync(library.Id, VideoKinds.Show, "Game of Thrones");
        var season = await host.AddItemAsync(library.Id, VideoKinds.Season, "Season 1", show.Id, index: 1);
        var file = Path.Combine(seasonFolder, "Game of Thrones - S01E01.mkv");
        await File.WriteAllTextAsync(file, "", Ct);
        var episode = await host.AddItemAsync(library.Id, VideoKinds.Episode, "Episode 1", season.Id, file, 1, library.Folders[0].Id);
        return (library, show, season, episode);
    }
}
