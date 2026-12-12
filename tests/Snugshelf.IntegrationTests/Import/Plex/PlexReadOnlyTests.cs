using System.Collections.Concurrent;
using System.Net;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Snugshelf.Core.Data;
using Snugshelf.Core.Entities;
using Snugshelf.Core.Import;
using Snugshelf.Import.Tests.Plex;
using Snugshelf.IntegrationTests.Database;
using Snugshelf.IntegrationTests.Postgres;

namespace Snugshelf.IntegrationTests.Import.Plex;

/// <summary>
/// Snugshelf schreibt nie in Plex (IMPORT „nur lesend“, Testplan §5): Vor dem Fake-Plex steht ein Wächter, der jede
/// Methode außer <c>GET</c> (und der GraphQL-Leseabfrage) mit 405 beantwortet und festhält. Darüber laufen Anlegen der Quelle, ein voller Lauf und der
/// Sync vor dem Löschen (<see cref="IHistorySync"/>) samt <c>/status/sessions</c>, alles mit dem echten Plex-Handler.
/// The run includes the watchlist step (D155 (h)): plex.tv users, discover watchlist, metadata GUIDs and the community
/// GraphQL watchlist, whose POST is the one allowed non-GET call and must carry a read query, never a mutation.
/// </summary>
public sealed class PlexReadOnlyTests(PostgresFixture postgres)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Source_setup_import_run_history_sync_and_sessions_send_only_get_requests(DatabaseKind kind)
    {
        var scenario = PlexWatchlistRunTests.Scenario();
        var seen = new ConcurrentQueue<(HttpMethod Method, string Host, string Path, string? Body)>();
        var (host, source) = await PlexExitCriterionTests.StartAsync(kind, postgres, scenario,
            () => new GetOnlyGuard(seen) { InnerHandler = scenario.Server.CreateHandler() });
        await using var _ = host;
        var friend = await host.AddUserAsync();
        var home = await host.AddUserAsync();
        Assert.Equal(HttpStatusCode.OK, (await host.SendAsync(HttpMethod.Put, $"/import/sources/{source.Id}/accounts", new
        {
            accounts = new[] { new { sourceAccountKey = "1", userId = (Guid?)host.AdminId }, new { sourceAccountKey = "1002", userId = (Guid?)friend }, new { sourceAccountKey = "1001", userId = (Guid?)home } },
        })).StatusCode);

        var run = await PlexExitCriterionTests.RunAsync(host, source.Id);
        Assert.Equal(ImportRunStatus.Succeeded, run.Status);
        Assert.Equal((3L, (string?)null), (run.Report!.Watchlist!.Wishes, run.Report.Watchlist.Error));

        Guid item;
        await using (var db = await host.ContextAsync())
        {
            item = await db.ImportSourceItems.Where(s => s.ImportSourceId == source.Id && s.ItemId != null).Select(s => s.ItemId!.Value).FirstAsync(Ct);
            await db.ImportSources.Where(s => s.Id == source.Id).ExecuteUpdateAsync(u => u
                .SetProperty(s => s.ParallelMode, true)
                .SetProperty(s => s.LastSuccessAt, DateTimeOffset.UtcNow.AddYears(-1)), Ct);
        }
        var sync = Assert.Single(await host.Host.Services.GetRequiredService<IHistorySync>().SyncItemsAsync([item], Ct));
        Assert.Equal(HistorySyncOutcome.Current, sync.Outcome);

        var writes = seen.Where(r => r.Method != HttpMethod.Get).ToList();
        Assert.NotEmpty(writes);
        Assert.All(writes, r =>
        {
            Assert.Equal((HttpMethod.Post, "community.plex.tv", "api"), (r.Method, r.Host, r.Path));
            Assert.True(GetOnlyGuard.IsReadQuery(r.Body), r.Body);
        });
        // Belegt nur etwas, wenn jeder lesende Weg auch gelaufen ist.
        var paths = seen.Select(r => r.Path).ToHashSet(StringComparer.Ordinal);
        Assert.Contains("identity", paths);
        Assert.Contains("accounts", paths);
        Assert.Contains("library/sections/1/all", paths);
        Assert.Contains("library/sections/2/allLeaves", paths);
        Assert.Contains("status/sessions/history/all", paths);
        Assert.Contains("status/sessions", paths);
        Assert.Contains($"api/servers/{PlexScenario.MachineIdentifier}/shared_servers", paths);
        Assert.Contains(seen, r => r.Host == PlexFakeServer.PlexTvHost);
        Assert.Contains(seen, r => (r.Host, r.Path) == (PlexFakeServer.PlexTvHost, "api/v2/user"));
        Assert.Contains(seen, r => (r.Host, r.Path) == (PlexFakeServer.PlexTvHost, "api/v2/friends"));
        Assert.Contains(seen, r => (r.Host, r.Path) == (PlexFakeServer.PlexTvHost, "api/home/users"));
        Assert.Contains(seen, r => (r.Host, r.Path) == ("discover.provider.plex.tv", "library/sections/watchlist/all"));
        Assert.Contains(seen, r => (r.Host, r.Path) == ("metadata.provider.plex.tv", "library/metadata/w-a"));
    }

    /// <summary>
    /// Lässt nur <c>GET</c> und die GraphQL-Leseabfrage an <c>community.plex.tv/api</c> zum Fake durch, jede andere Anfrage
    /// endet mit 405. Hält jede Anfrage samt Body fest.
    /// </summary>
    private sealed class GetOnlyGuard(ConcurrentQueue<(HttpMethod, string, string, string?)> seen) : DelegatingHandler
    {
        /// <summary>A GraphQL document that only reads: one <c>query</c> operation, no <c>mutation</c> or <c>subscription</c>.</summary>
        public static bool IsReadQuery(string? body)
        {
            if (body is null)
                return false;
            using var json = System.Text.Json.JsonDocument.Parse(body);
            if (!json.RootElement.TryGetProperty("query", out var query) || query.GetString() is not { } document)
                return false;
            var trimmed = document.TrimStart();
            return trimmed.StartsWith("query ", StringComparison.Ordinal)
                && !document.Contains("mutation", StringComparison.OrdinalIgnoreCase)
                && !document.Contains("subscription", StringComparison.OrdinalIgnoreCase);
        }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var uri = request.RequestUri!;
            var body = request.Content is null ? null : await request.Content.ReadAsStringAsync(cancellationToken);
            var path = uri.AbsolutePath.TrimStart('/');
            seen.Enqueue((request.Method, uri.Host, path, body));
            var allowed = request.Method == HttpMethod.Get
                || (request.Method == HttpMethod.Post && uri.Host == "community.plex.tv" && path == "api" && IsReadQuery(body));
            return allowed
                ? await base.SendAsync(request, cancellationToken)
                : new HttpResponseMessage(HttpStatusCode.MethodNotAllowed);
        }
    }
}
