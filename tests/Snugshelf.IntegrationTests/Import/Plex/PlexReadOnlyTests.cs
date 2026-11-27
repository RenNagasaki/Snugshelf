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
/// Methode außer <c>GET</c> mit 405 beantwortet und festhält. Darüber laufen Anlegen der Quelle, ein voller Lauf und der
/// Sync vor dem Löschen (<see cref="IHistorySync"/>) samt <c>/status/sessions</c>, alles mit dem echten Plex-Handler.
/// </summary>
public sealed class PlexReadOnlyTests(PostgresFixture postgres)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Source_setup_import_run_history_sync_and_sessions_send_only_get_requests(DatabaseKind kind)
    {
        var scenario = new PlexScenario(realLibrary: true);
        var seen = new ConcurrentQueue<(HttpMethod Method, string Host, string Path)>();
        var (host, source) = await PlexExitCriterionTests.StartAsync(kind, postgres, scenario,
            () => new GetOnlyGuard(seen) { InnerHandler = scenario.Server.CreateHandler() });
        await using var _ = host;

        var run = await PlexExitCriterionTests.RunAsync(host, source.Id);
        Assert.Equal(ImportRunStatus.Succeeded, run.Status);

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

        Assert.DoesNotContain(seen, r => r.Method != HttpMethod.Get);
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
    }

    /// <summary>Lässt nur <c>GET</c> zum Fake durch, jede andere Methode endet mit 405. Hält jede Anfrage fest.</summary>
    private sealed class GetOnlyGuard(ConcurrentQueue<(HttpMethod, string, string)> seen) : DelegatingHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var uri = request.RequestUri!;
            seen.Enqueue((request.Method, uri.Host, uri.AbsolutePath.TrimStart('/')));
            return request.Method == HttpMethod.Get
                ? base.SendAsync(request, cancellationToken)
                : Task.FromResult(new HttpResponseMessage(HttpStatusCode.MethodNotAllowed));
        }
    }
}
