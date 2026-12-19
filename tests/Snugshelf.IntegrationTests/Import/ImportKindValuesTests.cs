using System.Net;
using System.Text.Json.Nodes;
using Microsoft.Extensions.DependencyInjection;
using Snugshelf.Core.Data;
using Snugshelf.Core.Entities;
using Snugshelf.Core.Import;
using Snugshelf.Core.Jobs;
using Snugshelf.Import;
using Snugshelf.Import.Plex;
using Snugshelf.Import.Tests.Plex;
using Snugshelf.IntegrationTests.Database;
using Snugshelf.IntegrationTests.Import.Runs;
using Snugshelf.IntegrationTests.Metadata;
using Snugshelf.IntegrationTests.Postgres;

namespace Snugshelf.IntegrationTests.Import;

/// <summary>
/// The import DTOs keep the values of the import vocabulary <c>ImportItemKind</c> (D165): <c>SourceLibraryView</c>,
/// <c>ImportRunUnmatchedItem</c> and <c>ImportSourceItemView</c> answer <c>movie</c>, <c>show</c>, <c>season</c> and
/// <c>episode</c> over HTTP, once through the real Plex handler against the Plex fake and once through the fake source
/// for the kinds Plex never reports as items. Both providers.
/// </summary>
public sealed class ImportKindValuesTests(PostgresFixture postgres)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static async Task<JsonNode> JsonAsync(HttpResponseMessage response)
    {
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return JsonNode.Parse(await response.Content.ReadAsStringAsync(Ct))!;
    }

    private static Dictionary<string, string> KindByKey(JsonNode array, string key) =>
        array.AsArray().ToDictionary(n => n![key]!.GetValue<string>(), n => n!["kind"]!.GetValue<string>(), StringComparer.Ordinal);

    private static async Task<JsonNode> RunReportAsync(ItemHost host, Guid sourceId)
    {
        var accepted = await JsonAsync202(await host.SendAsync(HttpMethod.Post, "/import/runs", new ImportRunCreate(sourceId, DryRun: false)));
        var job = await host.WaitForJobAsync(accepted["jobId"]!.GetValue<Guid>());
        var runs = await JsonAsync(await host.SendAsync(HttpMethod.Get, $"/import/runs?importSourceId={sourceId}"));
        var runId = runs.AsArray().Single(r => r!["jobId"]!.GetValue<Guid>() == job.Id)!["id"]!.GetValue<Guid>();
        return (await JsonAsync(await host.SendAsync(HttpMethod.Get, $"/import/runs/{runId}")))["report"]!;
    }

    private static async Task<JsonNode> JsonAsync202(HttpResponseMessage response)
    {
        Assert.Equal(HttpStatusCode.Accepted, response.StatusCode);
        return JsonNode.Parse(await response.Content.ReadAsStringAsync(Ct))!;
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Plex_libraries_unmatched_items_and_stored_source_items_answer_movie_show_and_episode(DatabaseKind kind)
    {
        var scenario = new PlexScenario();
        await using var host = await ItemHost.StartAsync(kind, postgres, s =>
            s.AddHttpClient(PlexSource.HttpClientName).ConfigurePrimaryHttpMessageHandler(scenario.Server.CreateHandler));
        var movies = await host.CreateLibraryAsync("Filme", ItemHost.Movies, host.Folder("movies"));
        var shows = await host.CreateLibraryAsync("Serien", ItemHost.Shows, host.Folder("tv"));
        foreach (var library in new[] { movies.Id, shows.Id })
            Assert.Equal(HttpStatusCode.Accepted, (await host.SendAsync(HttpMethod.Post, $"/libraries/{library}/scan")).StatusCode);
        await host.WaitForIdleAsync(JobKinds.Scan);
        var source = await host.ReadAsync<ImportSourceView>(await host.SendAsync(HttpMethod.Post, "/import/sources",
            new ImportSourceCreate(PlexSource.Type, "Plex", PlexFakeServer.Url.ToString(), PlexScenario.OwnerToken,
                Libraries: [new ImportSourceLibraryView("1", movies.Id), new ImportSourceLibraryView("2", shows.Id)])), HttpStatusCode.Created);
        Assert.Equal(HttpStatusCode.OK, (await host.SendAsync(HttpMethod.Put, $"/import/sources/{source.Id}/accounts",
            new { accounts = new[] { new { sourceAccountKey = "1", userId = (Guid?)host.AdminId } } })).StatusCode);

        var test = await JsonAsync(await host.SendAsync(HttpMethod.Post, $"/import/sources/{source.Id}/test"));
        var report = await RunReportAsync(host, source.Id);
        var stored = await JsonAsync(await host.SendAsync(HttpMethod.Get, $"/import/sources/{source.Id}/items"));

        Assert.Equal(new Dictionary<string, string> { ["1"] = "movie", ["2"] = "show", ["3"] = "show", ["6"] = "show" }, KindByKey(test["libraries"]!, "key"));
        var unmatched = report["unmatchedItems"]!.AsArray()
            .Select(n => (Library: n!["sourceLibraryKey"]!.GetValue<string>(), Kind: n["kind"]!.GetValue<string>()))
            .CountBy(n => n).OrderBy(c => c.Key.Library, StringComparer.Ordinal).ToList();
        Assert.Equal([(("1", "movie"), 5), (("2", "episode"), 14)], unmatched.Select(c => (c.Key, c.Value)));
        var storedKinds = stored["items"]!.AsArray()
            .Select(n => (Library: n!["sourceLibraryKey"]!.GetValue<string>(), Kind: n["kind"]!.GetValue<string>()))
            .CountBy(n => n).OrderBy(c => c.Key.Library, StringComparer.Ordinal).ToList();
        Assert.Equal([(("1", "movie"), 2), (("2", "episode"), 9)], storedKinds.Select(c => (c.Key, c.Value)));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Source_items_of_every_import_kind_answer_their_lowercase_name(DatabaseKind kind)
    {
        await using var h = await RunHarness.StartAsync(kind, postgres);
        var shows = await h.Host.CreateLibraryAsync("Shows", ItemHost.Shows, h.Host.Folder("shows"));
        await using (var db = await h.Host.ContextAsync())
        {
            db.ImportSourceLibraries.Add(new ImportSourceLibrary { ImportSourceId = h.SourceId, SourceLibraryKey = "2", LibraryId = shows.Id });
            await db.SaveChangesAsync(Ct);
        }
        await h.MarkScannedAsync();
        h.Fake.Libraries.Add(new SourceLibrary("2", "Shows", ImportItemKind.Show, ImportHarness.T0.AddYears(-1)));
        var noIds = new Dictionary<string, string>();
        h.Fake.Items.AddRange(
        [
            new SourceItem("m", "1", ImportItemKind.Movie, noIds, null, null, "Unknown film", 1999, null, false),
            new SourceItem("s", "2", ImportItemKind.Show, noIds, null, null, "Unknown show", 2001, null, false),
            new SourceItem("se", "2", ImportItemKind.Season, noIds, null, null, "Season 1", 2001, null, false),
            new SourceItem("e", "2", ImportItemKind.Episode, noIds, new SourceEpisode(noIds, 1, 1, null, null), null, "Pilot", 2001, null, false),
        ]);
        await h.AddAccountAsync("acc");
        h.SetStates("acc", RunHarness.State("m", 1, [1]), RunHarness.State("s", 1, [2]), RunHarness.State("se", 1, [3]), RunHarness.State("e", 1, [4]));

        var test = await JsonAsync(await h.Host.SendAsync(HttpMethod.Post, $"/import/sources/{h.SourceId}/test"));
        var report = await RunReportAsync(h.Host, h.SourceId);
        var stored = await JsonAsync(await h.Host.SendAsync(HttpMethod.Get, $"/import/sources/{h.SourceId}/items"));

        var expected = new Dictionary<string, string> { ["m"] = "movie", ["s"] = "show", ["se"] = "season", ["e"] = "episode" };
        Assert.Equal(new Dictionary<string, string> { ["1"] = "movie", ["2"] = "show" }, KindByKey(test["libraries"]!, "key"));
        Assert.Equal(expected, KindByKey(report["unmatchedItems"]!, "sourceItemKey"));
        Assert.Equal(expected, KindByKey(stored["items"]!, "sourceItemKey"));
    }
}
