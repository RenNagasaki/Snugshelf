using System.Collections.Concurrent;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Snugshelf.Core.Data;
using Snugshelf.Core.Entities;
using Snugshelf.Core.Events;
using Snugshelf.IntegrationTests.Database;
using Snugshelf.IntegrationTests.Postgres;
using Snugshelf.LibraryTypes.Video;

namespace Snugshelf.IntegrationTests.Metadata;

/// <summary>
/// <c>Item.OriginalLanguage</c> from TMDB <c>original_language</c> (D162, work package "Original language"): ISO 639-1 only,
/// a refresh without the field keeps the stored value, and the language never counts as an identity change.
/// </summary>
public sealed class OriginalLanguageTests(PostgresFixture postgres)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static string Show(string? originalLanguage) => originalLanguage is null
        ? """{"id":1399,"name":"Ranma","first_air_date":"1989-04-15"}"""
        : $$"""{"id":1399,"name":"Ranma","first_air_date":"1989-04-15","original_language":"{{originalLanguage}}"}""";

    private static async Task<Dictionary<string, string?>> LanguagesAsync(ItemHost host)
    {
        await using var context = await host.ContextAsync();
        return await context.Items.AsNoTracking().ToDictionaryAsync(i => i.Title, i => i.OriginalLanguage, Ct);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Refresh_stores_iso_639_1_codes_only(DatabaseKind kind)
    {
        var web = new FakeWeb()
            .Json("/3/movie/1", """{"id":1,"title":"Japanese","original_language":"ja"}""")
            .Json("/3/movie/2", """{"id":2,"title":"No Language","original_language":"xx"}""")
            .Json("/3/movie/3", """{"id":3,"title":"Unknown Code","original_language":"cn"}""")
            .Json("/3/movie/4", """{"id":4,"title":"Missing Field"}""");
        await using var host = await ItemHost.StartAsync(kind, postgres, s => FakeProviders.Use(s, web));
        var root = host.Folder("movies");
        var library = await host.CreateLibraryAsync("Movies", ItemHost.Movies, root);
        var movies = new List<Item>();
        for (var id = 1; id <= 4; id++)
        {
            var folder = Path.Combine(root, $"Movie {id}");
            Directory.CreateDirectory(folder);
            var file = Path.Combine(folder, $"Movie {id}.mkv");
            await File.WriteAllTextAsync(file, "", Ct);
            await File.WriteAllTextAsync(Path.Combine(folder, $"Movie {id}.nfo"), $"""<movie><uniqueid type="tmdb" default="true">{id}</uniqueid></movie>""", Ct);
            movies.Add(await host.AddItemAsync(library.Id, VideoKinds.Movie, $"Movie {id}", file: file, folderId: library.Folders[0].Id));
        }

        foreach (var movie in movies)
            await host.RefreshItemAsync(movie.Id);

        Assert.Equal(
            new Dictionary<string, string?> { ["Japanese"] = "ja", ["No Language"] = null, ["Unknown Code"] = null, ["Missing Field"] = null },
            await LanguagesAsync(host));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task A_new_original_language_is_no_identity_change_and_a_refresh_without_it_keeps_it(DatabaseKind kind)
    {
        var web = new FakeWeb()
            .Json("/3/tv/1399", Show(null))
            .Json("/3/tv/1399/season/1", """{"name":"Season 1","episodes":[{"id":63056,"episode_number":1,"name":"Pilot"}]}""");
        await using var host = await ItemHost.StartAsync(kind, postgres, s => FakeProviders.Use(s, web));
        var root = host.Folder("shows");
        var library = await host.CreateLibraryAsync("Shows", ItemHost.Shows, root);
        var showFolder = Path.Combine(root, "Ranma (1989)");
        var seasonFolder = Path.Combine(showFolder, "Season 01");
        Directory.CreateDirectory(seasonFolder);
        await File.WriteAllTextAsync(Path.Combine(showFolder, "tvshow.nfo"), """<tvshow><uniqueid type="tmdb">1399</uniqueid></tvshow>""", Ct);
        var show = await host.AddItemAsync(library.Id, VideoKinds.Show, "Ranma");
        var season = await host.AddItemAsync(library.Id, VideoKinds.Season, "Season 1", show.Id, index: 1);
        var file = Path.Combine(seasonFolder, "Ranma - S01E01.mkv");
        await File.WriteAllTextAsync(file, "", Ct);
        await host.AddItemAsync(library.Id, VideoKinds.Episode, "Episode 1", season.Id, file, 1, library.Folders[0].Id);

        // The state of an item refreshed before the upgrade: matched, external ids stored, no original language.
        await host.RefreshItemAsync(show.Id);
        Assert.Equal(new Dictionary<string, string?> { ["Ranma"] = null, ["Season 1"] = null, ["Pilot"] = null }, await LanguagesAsync(host));
        var events = new ConcurrentQueue<ItemIdentityChanged>();
        host.Host.Services.GetRequiredService<IEventBus>().Subscribe<ItemIdentityChanged>(events.Enqueue);

        web.Json("/3/tv/1399", Show("ja"));
        await host.RefreshItemAsync(show.Id);
        Assert.Equal(new Dictionary<string, string?> { ["Ranma"] = "ja", ["Season 1"] = null, ["Pilot"] = null }, await LanguagesAsync(host));

        web.Json("/3/tv/1399", Show(null));
        await host.RefreshItemAsync(show.Id);
        Assert.Equal("ja", (await LanguagesAsync(host))["Ranma"]);

        web.Json("/3/tv/1399", Show("de"));
        await host.RefreshItemAsync(show.Id);
        Assert.Equal("de", (await LanguagesAsync(host))["Ranma"]);
        Assert.Empty(events);
    }
}
