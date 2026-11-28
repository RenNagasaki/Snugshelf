using System.Net;
using Microsoft.EntityFrameworkCore;
using Snugshelf.Core.Data;
using Snugshelf.Core.Entities;
using Snugshelf.Core.Jobs;
using Snugshelf.Data;
using Snugshelf.IntegrationTests.Database;
using Snugshelf.IntegrationTests.Postgres;
using Snugshelf.Server.Api;
using Snugshelf.Server.Libraries;

namespace Snugshelf.IntegrationTests.Metadata;

/// <summary>
/// Neu-Match nach geändertem Suchbegriff (D119): Serienordner ohne Jahr mit „ - “ suchte der Parser bis 2026-11-28 nur
/// mit dem Teil vor dem Strich („Star Trek - Deep Space Nine“ → „Star Trek“, TMDB 253). Der Refresh sucht mit dem Titel aus
/// dem Pfad neu, solange die ID aus einer Suche stammt, und nur, wenn sich der Suchbegriff geändert hat.
/// </summary>
public sealed class RematchTests(PostgresFixture postgres)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private const string Folder = "Star Trek - Deep Space Nine";

    private static FakeWeb Web() => new FakeWeb()
        .JsonFor("/3/search/tv", "query=Star Trek - Deep Space Nine&", """{"results":[{"id":580,"name":"Star Trek: Deep Space Nine","first_air_date":"1993-01-03","popularity":50}]}""")
        .Json("/3/search/tv", """{"results":[{"id":253,"name":"Star Trek","first_air_date":"1966-09-08","popularity":60}]}""")
        .Json("/3/tv/253", """{"id":253,"name":"Star Trek","first_air_date":"1966-09-08"}""")
        .Json("/3/tv/253/season/1", """{"name":"Season 1","episodes":[{"id":1001,"episode_number":1,"name":"The Man Trap"}]}""")
        .Json("/3/tv/580", """{"id":580,"name":"Star Trek: Deep Space Nine","first_air_date":"1993-01-03"}""")
        .Json("/3/tv/580/season/1", """{"name":"Season 1","episodes":[{"id":5801,"episode_number":1,"name":"Emissary"}]}""");

    /// <summary>Wie ein Bestand vor D119: Serie mit TMDB 253 aus der alten Suche, Titel und Jahr von TMDB, kein Suchbegriff.</summary>
    private static async Task<(LibraryView Library, Item Show, Item Episode)> WrongMatchAsync(ItemHost host)
    {
        var root = host.Folder("shows");
        var library = await host.CreateLibraryAsync("Shows", ItemHost.Shows, root);
        var seasonFolder = Path.Combine(root, Folder, "Season 01");
        Directory.CreateDirectory(seasonFolder);
        var file = Path.Combine(seasonFolder, $"{Folder} - S01E01 - Emissary.mkv");
        await File.WriteAllTextAsync(file, "", Ct);
        var show = await host.AddItemAsync(library.Id, ItemKind.Show, "Star Trek");
        var season = await host.AddItemAsync(library.Id, ItemKind.Season, "Season 1", show.Id, index: 1);
        var episode = await host.AddItemAsync(library.Id, ItemKind.Episode, "The Man Trap", season.Id, file, 1, library.Folders[0].Id);
        await using var context = await host.ContextAsync();
        await context.Items.Where(i => i.Id == show.Id).ExecuteUpdateAsync(s => s.SetProperty(i => i.Year, 1966), Ct);
        context.ExternalIds.AddRange(
            new ExternalId { ItemId = show.Id, Provider = "tmdb", Value = "253" },
            new ExternalId { ItemId = episode.Id, Provider = "tmdb", Value = "1001" });
        await context.SaveChangesAsync(Ct);
        return (library, show, episode);
    }

    private static async Task RefreshAsync(ItemHost host, Guid itemId)
    {
        var accepted = await host.ReadAsync<JobAccepted>(await host.SendAsync(HttpMethod.Post, $"/items/{itemId}/refresh"), HttpStatusCode.Accepted);
        await host.WaitForJobAsync(accepted.JobId);
    }

    private static async Task<(string? Show, string? Episode, string Title, string? Query)> StateAsync(ItemHost host, Item show, Item episode)
    {
        await using var context = await host.ContextAsync();
        var item = await context.Items.SingleAsync(i => i.Id == show.Id, Ct);
        var ids = await context.ExternalIds.Where(e => e.Provider == "tmdb" && (e.ItemId == show.Id || e.ItemId == episode.Id)).ToListAsync(Ct);
        return (ids.SingleOrDefault(e => e.ItemId == show.Id)?.Value, ids.SingleOrDefault(e => e.ItemId == episode.Id)?.Value, item.Title, item.MatchQuery);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Refresh_searches_again_with_the_title_from_the_path_and_replaces_a_search_match(DatabaseKind kind)
    {
        var web = Web();
        await using var host = await ItemHost.StartAsync(kind, postgres, s => FakeProviders.Use(s, web));
        var (_, show, episode) = await WrongMatchAsync(host);

        await RefreshAsync(host, show.Id);

        Assert.Equal(("580", "5801", "Star Trek: Deep Space Nine", $"{Folder}|"), await StateAsync(host, show, episode));
    }

    [Fact]
    public async Task An_unchanged_search_term_does_not_search_again()
    {
        var web = Web();
        await using var host = await ItemHost.StartAsync(DatabaseKind.Sqlite, postgres, s => FakeProviders.Use(s, web));
        var (_, show, episode) = await WrongMatchAsync(host);
        await RefreshAsync(host, show.Id);

        // TMDB liefert für denselben Begriff inzwischen einen anderen Treffer: Der Match bleibt, gesucht wird nicht neu.
        web.JsonFor("/3/search/tv", "query=Star Trek - Deep Space Nine&", """{"results":[{"id":999,"name":"Other","popularity":90}]}""");
        await RefreshAsync(host, show.Id);

        Assert.Equal(("580", "5801", "Star Trek: Deep Space Nine", $"{Folder}|"), await StateAsync(host, show, episode));
    }

    [Fact]
    public async Task A_fix_match_is_never_searched_again()
    {
        var web = Web();
        await using var host = await ItemHost.StartAsync(DatabaseKind.Sqlite, postgres, s => FakeProviders.Use(s, web));
        var (_, show, episode) = await WrongMatchAsync(host);

        var accepted = await host.ReadAsync<JobAccepted>(await host.SendAsync(HttpMethod.Post, $"/items/{show.Id}/match", new { provider = "tmdb", value = "253" }), HttpStatusCode.Accepted);
        await host.WaitForJobAsync(accepted.JobId);
        await RefreshAsync(host, show.Id);

        Assert.Equal(("253", "1001", "Star Trek", null), await StateAsync(host, show, episode));
    }

    [Fact]
    public async Task A_safe_id_from_the_path_is_never_searched_again()
    {
        var web = Web();
        await using var host = await ItemHost.StartAsync(DatabaseKind.Sqlite, postgres, s => FakeProviders.Use(s, web));
        var root = host.Folder("shows");
        var library = await host.CreateLibraryAsync("Shows", ItemHost.Shows, root);
        var seasonFolder = Path.Combine(root, Folder + " {tmdb-253}", "Season 01");
        Directory.CreateDirectory(seasonFolder);
        var file = Path.Combine(seasonFolder, $"{Folder} - S01E01.mkv");
        await File.WriteAllTextAsync(file, "", Ct);
        var show = await host.AddItemAsync(library.Id, ItemKind.Show, "Star Trek");
        var season = await host.AddItemAsync(library.Id, ItemKind.Season, "Season 1", show.Id, index: 1);
        var episode = await host.AddItemAsync(library.Id, ItemKind.Episode, "Episode 1", season.Id, file, 1, library.Folders[0].Id);

        await RefreshAsync(host, show.Id);

        Assert.Equal(("253", "1001", "Star Trek", null), await StateAsync(host, show, episode));
    }

    [Fact]
    public async Task Without_a_hit_or_with_tmdb_down_the_old_match_stays()
    {
        var web = Web();
        await using var host = await ItemHost.StartAsync(DatabaseKind.Sqlite, postgres, s => FakeProviders.Use(s, web));
        var (_, show, episode) = await WrongMatchAsync(host);

        web.Down = true;
        await RefreshAsync(host, show.Id);
        Assert.Equal(("253", "1001", "Star Trek", null), await StateAsync(host, show, episode));

        web.Down = false;
        web.JsonFor("/3/search/tv", "query=Star Trek - Deep Space Nine&", """{"results":[]}""");
        await RefreshAsync(host, show.Id);
        Assert.Equal(("253", "1001", "Star Trek", $"{Folder}|"), await StateAsync(host, show, episode));
    }
}
