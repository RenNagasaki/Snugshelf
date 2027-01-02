using System.Net;
using Microsoft.EntityFrameworkCore;
using Snugshelf.Core.Data;
using Snugshelf.Core.Entities;
using Snugshelf.Import;
using Snugshelf.IntegrationTests.Database;
using Snugshelf.IntegrationTests.Postgres;
using Snugshelf.Tests.Shared.Plex;

namespace Snugshelf.IntegrationTests.Import.Plex;

/// <summary>Watchlist step of an admin run (D155 (h)): owner and visible friend imported, a private friend counted, an entry without TMDB id reported.</summary>
public sealed class PlexWatchlistRunTests(PostgresFixture postgres)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    /// <summary>Owner, friend <c>1002</c> (visible) and home user <c>1001</c> (private) with their watchlist answers; also used by <see cref="PlexReadOnlyTests"/>.</summary>
    internal static PlexScenario Scenario()
    {
        var scenario = new PlexScenario(realLibrary: true);
        var s = scenario.Server;
        s.On(r => r.Host == PlexFakeServer.PlexTvHost && r.Path == "api/v2/user" ? new PlexResponse(HttpStatusCode.OK, """{"id":1,"uuid":"owner-uuid","title":"Besitzer"}""") : null);
        s.On(r => r.Host == PlexFakeServer.PlexTvHost && r.Path == "api/v2/friends"
            ? new PlexResponse(HttpStatusCode.OK, """[{"id":1002,"uuid":"friend-uuid","title":"Freundin"}]""") : null);
        s.On(r => r.Host == PlexFakeServer.PlexTvHost && r.Path == "api/home/users"
            ? new PlexResponse(HttpStatusCode.OK, """<MediaContainer><User id="1001" uuid="home-uuid" title="Heim"/></MediaContainer>""", "application/xml") : null);
        s.On(r => r.Host == "discover.provider.plex.tv" && r.Path == "library/sections/watchlist/all" && r.Token == PlexScenario.OwnerToken
            ? new PlexResponse(HttpStatusCode.OK, """{"MediaContainer":{"totalSize":2,"Metadata":[{"ratingKey":"w-a","type":"movie","watchlistedAt":1700000000},{"ratingKey":"w-none","type":"movie"}]}}""")
            : null);
        s.On(r => r.Host == "community.plex.tv" && r.Body!.Contains("\"friend-uuid\"", StringComparison.Ordinal)
            ? new PlexResponse(HttpStatusCode.OK, """{"data":{"user":{"watchlist":{"nodes":[{"id":"w-a","type":"MOVIE"},{"id":"w-b","type":"SHOW"}],"pageInfo":{"hasNextPage":false}}}}}""")
            : null);
        s.On(r => r.Host == "community.plex.tv" && r.Body!.Contains("\"home-uuid\"", StringComparison.Ordinal)
            ? new PlexResponse(HttpStatusCode.OK, """{"errors":[{"message":"private"}],"data":{"user":null}}""") : null);
        s.On(r => r.Host == "metadata.provider.plex.tv" && r.Path == "library/metadata/w-a"
            ? new PlexResponse(HttpStatusCode.OK, """{"MediaContainer":{"Metadata":[{"type":"movie","title":"Erstes","year":2020,"Guid":[{"id":"tmdb://6601"}]}]}}""") : null);
        s.On(r => r.Host == "metadata.provider.plex.tv" && r.Path == "library/metadata/w-b"
            ? new PlexResponse(HttpStatusCode.OK, """{"MediaContainer":{"Metadata":[{"type":"show","title":"Zweites","year":2021,"Guid":[{"id":"tvdb://7701"},{"id":"tmdb://6602"}]}]}}""") : null);
        s.On(r => r.Host == "metadata.provider.plex.tv" && r.Path == "library/metadata/w-none"
            ? new PlexResponse(HttpStatusCode.OK, """{"MediaContainer":{"Metadata":[{"type":"movie","title":"Ohne Kennung","year":1999,"Guid":[{"id":"imdb://tt0000002"}]}]}}""") : null);
        return scenario;
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Owner_and_friend_watchlists_become_wishes_and_a_private_one_is_counted(DatabaseKind kind)
    {
        var scenario = Scenario();
        var (host, source) = await PlexExitCriterionTests.StartAsync(kind, postgres, scenario, scenario.Server.CreateHandler);
        await using var _ = host;
        var friend = await host.AddUserAsync();
        var home = await host.AddUserAsync();
        Assert.Equal(HttpStatusCode.OK, (await host.SendAsync(HttpMethod.Put, $"/import/sources/{source.Id}/accounts", new
        {
            accounts = new[] { new { sourceAccountKey = "1", userId = (Guid?)host.AdminId }, new { sourceAccountKey = "1002", userId = (Guid?)friend }, new { sourceAccountKey = "1001", userId = (Guid?)home } },
        })).StatusCode);

        var run = await PlexExitCriterionTests.RunAsync(host, source.Id);

        var report = Assert.IsType<ImportRunWatchlistReport>(run.Report!.Watchlist);
        Assert.Equal((0L, 3L, 0L, (string?)null), (report.OnShelf, report.Wishes, report.Unchanged, report.Error));
        Assert.Equal(["1001"], report.PrivateAccounts);
        var skipped = Assert.Single(report.Skipped);
        Assert.Equal(("1", "Ohne Kennung", 1999, DiscoverKind.Movie), (skipped.SourceAccountKey, skipped.Title, skipped.Year, skipped.Kind));
        await using var db = await host.ContextAsync();
        var wishes = await db.WatchlistWishes.AsNoTracking().OrderBy(w => w.CatalogueKey).Select(w => new { w.UserId, w.CatalogueProvider, w.CatalogueKey, w.Kind, w.AddedAt }).ToListAsync(Ct);
        Assert.Equal([(host.AdminId, "tmdb", "6601", DiscoverKind.Movie), (friend, "tmdb", "6601", DiscoverKind.Movie), (friend, "tmdb", "6602", DiscoverKind.Show)],
            wishes.Select(w => (w.UserId, w.CatalogueProvider, w.CatalogueKey, w.Kind)).OrderBy(w => w.CatalogueKey).ThenBy(w => w.UserId == host.AdminId ? 0 : 1));
        Assert.Equal(DateTimeOffset.FromUnixTimeSeconds(1_700_000_000), wishes.Single(w => w.UserId == host.AdminId).AddedAt);
        Assert.False(await db.WatchlistWishes.AnyAsync(w => w.UserId == home, Ct));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task A_watchlist_answered_with_429_ends_only_the_watchlist_step(DatabaseKind kind)
    {
        var scenario = Scenario();
        scenario.Server.On(r => r.Host == "discover.provider.plex.tv" ? new PlexResponse(HttpStatusCode.TooManyRequests, "") : null);
        var (host, source) = await PlexExitCriterionTests.StartAsync(kind, postgres, scenario, scenario.Server.CreateHandler);
        await using var _ = host;

        var run = await PlexExitCriterionTests.RunAsync(host, source.Id);

        Assert.Equal(ImportRunStatus.Succeeded, run.Status);
        Assert.Equal((0L, PlexSeams.RateLimited), (run.Report!.Watchlist!.Wishes, run.Report.Watchlist.Error));
        Assert.Equal(14, run.Report.Libraries.Single(l => l.SourceLibraryKey == "1").Items);
        Assert.Equal(3, scenario.Server.Requests.Count(r => r.Host == "discover.provider.plex.tv"));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task A_run_without_the_watchlist_option_leaves_the_watchlists_alone(DatabaseKind kind)
    {
        var scenario = Scenario();
        var (host, source) = await PlexExitCriterionTests.StartAsync(kind, postgres, scenario, scenario.Server.CreateHandler);
        await using var _ = host;

        var accepted = await host.ReadAsync<System.Text.Json.Nodes.JsonObject>(await host.SendAsync(HttpMethod.Post, "/import/runs",
            new ImportRunCreate(source.Id, DryRun: false, Watchlist: false)), HttpStatusCode.Accepted);
        await host.WaitForJobAsync(Guid.Parse((string)accepted["jobId"]!));

        await using var db = await host.ContextAsync();
        Assert.False(await db.WatchlistWishes.AnyAsync(Ct));
        Assert.DoesNotContain(scenario.Server.Requests, r => r.Host == "discover.provider.plex.tv");
        var report = Snugshelf.Import.Runs.ImportRunReports.Read((await db.ImportRuns.AsNoTracking().SingleAsync(Ct)).Report);
        Assert.NotNull(report);
        Assert.Null(report.Watchlist);
    }
}
