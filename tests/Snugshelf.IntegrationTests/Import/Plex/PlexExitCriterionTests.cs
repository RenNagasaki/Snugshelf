using System.Net;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Snugshelf.Core.Data;
using Snugshelf.Core.Entities;
using Snugshelf.Core.Jobs;
using Snugshelf.Core.Paths;
using Snugshelf.Import;
using Snugshelf.Import.Plex;
using Snugshelf.Import.Tests.Plex;
using Snugshelf.IntegrationTests.Database;
using Snugshelf.IntegrationTests.Metadata;
using Snugshelf.IntegrationTests.Postgres;
using Snugshelf.IntegrationTests.Scanning;
using Snugshelf.Scanning.Probing;

namespace Snugshelf.IntegrationTests.Import.Plex;

/// <summary>
/// Ausstiegskriterium M3.5 (ROADMAP, Review N-9): Import mit dem echten Plex-Handler gegen die aufgezeichneten Antworten
/// (<c>fixtures/plex/real-anonymized/</c>) und eine Bibliothek aus deren Pfaden, gescannt vom echten Scanner. Die externen
/// IDs der Fixture sind erfunden, Treffer gehen nur über den Pfad (Mapping <c>/data/movies</c>, <c>/data/tv</c>,
/// <c>src/Snugshelf.Import/Plex/CLAUDE.md</c>). Weniger als 2 % Ungematchte je Bibliothek, und ein zweiter Lauf ändert nichts.
/// </summary>
public sealed class PlexExitCriterionTests(PostgresFixture postgres)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static IEnumerable<string> FixturePaths(string fixture) =>
        JsonNode.Parse(PlexFakeServer.Fixture("real-anonymized", fixture))!["MediaContainer"]!["Metadata"]!.AsArray()
            .SelectMany(m => m!["Media"]!.AsArray()).SelectMany(m => m!["Part"]!.AsArray()).Select(p => (string)p!["file"]!).Distinct();

    /// <summary>Legt jede Datei der Fixture unter <paramref name="root"/> an, relativ zu <paramref name="prefix"/>.</summary>
    private static int Materialize(string fixture, string prefix, string root)
    {
        var count = 0;
        foreach (var path in FixturePaths(fixture))
        {
            Assert.StartsWith(prefix + "/", path, StringComparison.Ordinal);
            var local = Path.Combine(root, path[(prefix.Length + 1)..].Replace('/', Path.DirectorySeparatorChar));
            Directory.CreateDirectory(Path.GetDirectoryName(local)!);
            File.WriteAllText(local, "video");
            count++;
        }
        return count;
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Recorded_plex_answers_match_more_than_98_percent_by_path_and_a_second_run_changes_nothing(DatabaseKind kind)
    {
        var scenario = new PlexScenario(realLibrary: true);
        await using var host = await ItemHost.StartAsync(kind, postgres, s =>
        {
            s.AddSingleton<IMediaProbe>(new FakeProbe());
            s.AddHttpClient(PlexSource.HttpClientName).ConfigurePrimaryHttpMessageHandler(scenario.Server.CreateHandler);
        });
        var moviesRoot = host.Folder("movies");
        var tvRoot = host.Folder("tv");
        Assert.Equal(14, Materialize("linux-movies-owner.json", "/data/movies", moviesRoot));
        Assert.True(Materialize("linux-episodes-owner.json", "/data/tv", tvRoot) >= 18);
        var movies = await host.CreateLibraryAsync("Filme", ItemHost.Movies, moviesRoot);
        var shows = await host.CreateLibraryAsync("Serien", ItemHost.Shows, tvRoot);
        foreach (var library in new[] { movies.Id, shows.Id })
            Assert.Equal(HttpStatusCode.Accepted, (await host.SendAsync(HttpMethod.Post, $"/libraries/{library}/scan")).StatusCode);
        await host.WaitForIdleAsync(JobKinds.Scan);

        var source = await host.ReadAsync<ImportSourceView>(await host.SendAsync(HttpMethod.Post, "/import/sources",
            new ImportSourceCreate(PlexSource.Type, "Plex", PlexFakeServer.Url.ToString(), PlexScenario.OwnerToken,
                PathMappings: [new PathMapping("/data/movies", moviesRoot), new PathMapping("/data/tv", tvRoot)],
                Libraries: [new ImportSourceLibraryView("1", movies.Id), new ImportSourceLibraryView("2", shows.Id)])), HttpStatusCode.Created);
        Assert.Equal(HttpStatusCode.OK, (await host.SendAsync(HttpMethod.Put, $"/import/sources/{source.Id}/accounts",
            new { accounts = new[] { new { sourceAccountKey = "1", userId = (Guid?)host.AdminId } } })).StatusCode);

        var first = await RunAsync(host, source.Id);
        var second = await RunAsync(host, source.Id);

        var report = first.Report!;
        Assert.Equal(["1", "2"], report.Libraries.Select(l => l.SourceLibraryKey).Order());
        Assert.Equal(14, report.Libraries.Single(l => l.SourceLibraryKey == "1").Items);
        Assert.Equal(20, report.Libraries.Single(l => l.SourceLibraryKey == "2").Items);
        Assert.All(report.Libraries, l => Assert.True(l.UnmatchedRatio < 0.02, $"{l.SourceLibraryKey}: {l.Unmatched} unmatched, {l.Conflicts} conflicts of {l.Items}"));
        Assert.Equal(["Filme", "Serien"], report.Libraries.Select(l => l.SourceLibraryName).Order());

        // Zweimal importieren = einmal importieren, auch mit dem echten Handler.
        var again = second.Report!;
        Assert.All(again.Users, u => Assert.Equal(0, u.Imported));
        await using var db = await host.ContextAsync();
        // Gespeichert werden Quell-Items mit Zustand eines zugeordneten Accounts, keins davon ohne Treffer.
        var stored = await db.ImportSourceItems.Where(s => s.ImportSourceId == source.Id).Select(s => s.Status).ToListAsync(Ct);
        Assert.Equal(again.Users.Sum(u => u.Unchanged), stored.Count);
        Assert.All(stored, s => Assert.Equal(ImportMatchStatus.Matched, s));
    }

    private static async Task<ImportRunView> RunAsync(ItemHost host, Guid sourceId)
    {
        var accepted = await host.ReadAsync<JsonObject>(await host.SendAsync(HttpMethod.Post, "/import/runs", new ImportRunCreate(sourceId, DryRun: false)),
            HttpStatusCode.Accepted);
        var jobId = Guid.Parse((string)accepted["jobId"]!);
        await host.WaitForJobAsync(jobId);
        var runs = await host.ReadAsync<List<ImportRunView>>(await host.SendAsync(HttpMethod.Get, $"/import/runs?importSourceId={sourceId}"));
        var run = runs.Single(r => r.JobId == jobId);
        return await host.ReadAsync<ImportRunView>(await host.SendAsync(HttpMethod.Get, $"/import/runs/{run.Id}"));
    }
}
