using System.Net;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Snugshelf.Core.Data;
using Snugshelf.Core.Entities;
using Snugshelf.Core.Jobs;
using Snugshelf.Import;
using Snugshelf.IntegrationTests.Database;
using Snugshelf.IntegrationTests.Metadata;
using Snugshelf.IntegrationTests.Postgres;
using Snugshelf.LibraryTypes.Video;
using Snugshelf.Tests.Shared.Plex;

namespace Snugshelf.IntegrationTests.Import.Plex;

/// <summary>
/// Work package m8-plex-addon scope 6 through the host: a Plex library, account and history with entries the host would refuse.
/// The run succeeds, repairs or leaves out exactly these and imports the others. Both providers.
/// </summary>
public sealed class PlexBadEntriesTests(PostgresFixture postgres)
{
    private const long PlayedAt = 1_700_000_000;
    private const long OutOfRange = 999_999_999_999_999;

    private static readonly string CutTitle = new('a', 499);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static JsonObject Movie(int n, string title, string? guid = null, string? file = null) => new()
    {
        ["ratingKey"] = $"{7000 + n}", ["type"] = "movie", ["title"] = title, ["year"] = 2001, ["guid"] = guid ?? $"plex://bad/{n}", ["addedAt"] = PlayedAt,
        ["librarySectionID"] = 1, ["viewCount"] = 1, ["lastViewedAt"] = PlayedAt + n,
        ["Guid"] = new JsonArray(new JsonObject { ["id"] = $"tmdb://{9000 + n}" }),
        ["Media"] = new JsonArray(new JsonObject { ["Part"] = new JsonArray(new JsonObject { ["file"] = file ?? $"/data/movies/{n}.mkv" }) }),
    };

    private static JsonObject Play(int n, long viewedAt) => new()
    {
        ["historyKey"] = $"/status/sessions/history/{100 + n}", ["ratingKey"] = $"{7000 + n}", ["librarySectionID"] = "1", ["type"] = "movie", ["viewedAt"] = viewedAt, ["accountID"] = 1,
    };

    private static string Answer(string list, params JsonObject[] entries) =>
        new JsonObject { ["MediaContainer"] = new JsonObject { [list] = new JsonArray([.. entries]) } }.ToJsonString();

    /// <summary>Ten movies, numbers 3 and 6 with a key that cannot be stored, number 10 without a local title.</summary>
    private static PlexScenario Scenario()
    {
        var badTime = Movie(7, "Time");
        badTime["lastViewedAt"] = OutOfRange;
        badTime["addedAt"] = OutOfRange;
        var badId = Movie(8, "Id");
        badId["year"] = OutOfRange;
        badId["Guid"]!.AsArray().Add(new JsonObject { ["id"] = "imdb://" + new string('7', 300) });
        var scenario = new PlexScenario();
        var server = scenario.Server;
        server.On("accounts", Answer("Account", new JsonObject { ["id"] = 1, ["name"] = "Ow\0ner" }, new JsonObject { ["id"] = new string('8', 201), ["name"] = "Long" }));
        server.On("library/sections", Answer("Directory",
            new JsonObject { ["key"] = "1", ["type"] = "movie", ["title"] = "Fil\0me" },
            new JsonObject { ["key"] = "1", ["type"] = "movie", ["title"] = "Second" },
            new JsonObject { ["key"] = new string('9', 257), ["type"] = "movie", ["title"] = "Long" }));
        server.On("library/sections/1/all", Answer("Metadata",
            Movie(1, "Good"),
            Movie(2, CutTitle + "\U0001F600 and the rest"),
            Movie(3, "Long guid", "plex://" + new string('g', 600)),
            Movie(4, "Long path", file: "/data/movies/" + new string('p', 1100) + ".mkv"),
            Movie(5, "Nul\0l"),
            Movie(6, "Control key", "plex://bad\u0001key"),
            badTime,
            badId,
            Movie(9, "Path with nul", file: "/data/movies/\0.mkv"),
            Movie(10, "Un\0known")));
        server.On("status/sessions/history/all", Answer("Metadata",
            [.. Enumerable.Range(1, 10).Select(n => Play(n, n == 7 ? OutOfRange : PlayedAt + n))]));
        return scenario;
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task A_run_with_bad_entries_succeeds_and_imports_every_other_entry(DatabaseKind kind)
    {
        var scenario = Scenario();
        await using var host = await ItemHost.StartAsync(kind, postgres, s => PlexSeams.Use(s, scenario.Server.CreateHandler));
        var movies = await host.CreateLibraryAsync("Filme", ItemHost.Movies, host.Folder("movies"));
        Assert.Equal(HttpStatusCode.Accepted, (await host.SendAsync(HttpMethod.Post, $"/libraries/{movies.Id}/scan")).StatusCode);
        await host.WaitForIdleAsync(JobKinds.Scan);
        var numbers = new Dictionary<Guid, int>();
        foreach (var n in Enumerable.Range(1, 9))
        {
            var item = await host.AddItemAsync(movies.Id, VideoKinds.Movie, $"Local {n}");
            numbers[item.Id] = n;
            await using var seed = await host.ContextAsync();
            seed.ExternalIds.Add(new ExternalId { ItemId = item.Id, Provider = "tmdb", Value = $"{9000 + n}" });
            await seed.SaveChangesAsync(Ct);
        }
        var source = await host.ReadAsync<ImportSourceView>(await host.SendAsync(HttpMethod.Post, "/import/sources",
            new ImportSourceCreate(PlexSeams.Type, "Plex", PlexFakeServer.Url.ToString(), PlexScenario.OwnerToken, Libraries: [new("1", movies.Id)])), HttpStatusCode.Created);
        Assert.Equal(HttpStatusCode.OK, (await host.SendAsync(HttpMethod.Put, $"/import/sources/{source.Id}/accounts",
            new { accounts = new[] { new { sourceAccountKey = "1", userId = host.AdminId } } })).StatusCode);

        var first = await PlexExitCriterionTests.RunAsync(host, source.Id);
        var second = await PlexExitCriterionTests.RunAsync(host, source.Id);

        Assert.Equal((ImportRunStatus.Succeeded, ImportRunStatus.Succeeded), (first.Status, second.Status));
        var library = Assert.Single(first.Report!.Libraries);
        Assert.Equal(("Filme", 8L, 1L, 0L), (library.SourceLibraryName, library.Items, library.Unmatched, library.Conflicts));
        Assert.Equal(new Dictionary<string, string> { ["1"] = "Owner" }, first.Report.AccountNames);
        Assert.Equal(["Unknown"], first.Report.UnmatchedItems.Select(u => u.Title));
        Assert.Equal((0L, 0L), (Assert.Single(second.Report!.Users).Imported, second.Report.Users[0].Plays));

        await using var db = await host.ContextAsync();
        var rows = await db.ImportSourceItems.AsNoTracking().Where(s => s.ImportSourceId == source.Id).ToListAsync(Ct);
        Assert.Equal(
            [(1, "Good", 2001), (2, CutTitle, 2001), (4, "Long path", 2001), (5, "Null", 2001), (7, "Time", 2001), (8, "Id", null), (9, "Path with nul", 2001)],
            rows.Where(r => r.ItemId is not null).Select(r => (N: numbers[r.ItemId!.Value], r.Title!, r.Year)).OrderBy(r => r.N));
        Assert.Equal(["1:plex://bad/4", "1:plex://bad/9"], rows.Where(r => r.SourcePath is null).Select(r => r.SourceItemKey).Order(StringComparer.Ordinal));
        var plays = await db.PlayEvents.AsNoTracking().Where(e => e.ImportSourceId == source.Id && e.ItemId != null).ToListAsync(Ct);
        Assert.Equal([1, 2, 4, 5, 8, 9], plays.Select(e => numbers[e.ItemId!.Value]).Order());
        var states = await db.UserItemStates.AsNoTracking().Where(s => s.UserId == host.AdminId).ToListAsync(Ct);
        Assert.Equal([1, 2, 4, 5, 7, 8, 9], states.Where(s => s.Watched).Select(s => numbers[s.ItemId]).Order());
        // The plays of the two entries left out and the one without a time.
        var results = await db.Jobs.AsNoTracking().Where(j => j.Kind == JobKinds.ImportRun).Select(j => j.Result!).ToListAsync(Ct);
        Assert.Equal([3L, 3L], results.Select(r => (long)JsonNode.Parse(r)!["import.skipped-entries"]!));
        Assert.Contains(host.Host.Logs.RenderedWithProperties(), l => l.StartsWith("2 entries of a Plex library were left out", StringComparison.Ordinal));
        Assert.False(await db.AdminNotices.AnyAsync(n => n.Code == "addon.handler_failed", Ct));
    }
}
