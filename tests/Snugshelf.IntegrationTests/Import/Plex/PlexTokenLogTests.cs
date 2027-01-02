using System.Net;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Snugshelf.Core.Data;
using Snugshelf.Core.Entities;
using Snugshelf.Core.Import;
using Snugshelf.Core.Jobs;
using Snugshelf.Import;
using Snugshelf.IntegrationTests.Database;
using Snugshelf.IntegrationTests.Metadata;
using Snugshelf.IntegrationTests.Postgres;
using Snugshelf.LibraryTypes.Video;
using Snugshelf.Tests.Shared.Plex;

namespace Snugshelf.IntegrationTests.Import.Plex;

/// <summary>
/// Review M3.5 M-8: with the real host (Serilog) and the fake Plex, a source is set up, a run reads every library and
/// account, a history sync asks the running playbacks and the account list meets a dead plex.tv. No token (owner, from
/// <c>shared_servers</c>) is in a log event or one of its properties.
/// </summary>
public sealed class PlexTokenLogTests(PostgresFixture postgres)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task No_token_reaches_the_log_during_a_full_read(DatabaseKind kind)
    {
        var scenario = new PlexScenario();
        await using var host = await ItemHost.StartAsync(kind, postgres, s => PlexSeams.Use(s, scenario.Server.CreateHandler));
        var movies = await host.CreateLibraryAsync("Filme", ItemHost.Movies, host.Folder("movies"));
        var shows = await host.CreateLibraryAsync("Serien", ItemHost.Shows, host.Folder("tv"));
        foreach (var library in new[] { movies.Id, shows.Id })
            Assert.Equal(HttpStatusCode.Accepted, (await host.SendAsync(HttpMethod.Post, $"/libraries/{library}/scan")).StatusCode);
        await host.WaitForIdleAsync(JobKinds.Scan);
        var item = await host.AddItemAsync(movies.Id, VideoKinds.Movie, "Leuchtturm");
        var source = await host.ReadAsync<ImportSourceView>(await host.SendAsync(HttpMethod.Post, "/import/sources",
            new ImportSourceCreate(PlexSeams.Type, "Plex", PlexFakeServer.Url.ToString(), PlexScenario.OwnerToken, ParallelMode: true,
                Libraries: [new("1", movies.Id), new("2", shows.Id), new("3", shows.Id), new("6", shows.Id)])), HttpStatusCode.Created);
        var accounts = new List<object>();
        foreach (var account in new[] { PlexScenario.OwnerAccountKey, "1001", "1002", "1003" })
            accounts.Add(new { sourceAccountKey = account, userId = await host.AddUserAsync() });
        Assert.Equal(HttpStatusCode.OK, (await host.SendAsync(HttpMethod.Put, $"/import/sources/{source.Id}/accounts", new { accounts })).StatusCode);

        var run = await PlexExitCriterionTests.RunAsync(host, source.Id);
        await using (var db = await host.ContextAsync())
        {
            Assert.Equal(36, await db.PlayEvents.CountAsync(e => e.ImportSourceId == source.Id, Ct));
            await db.ImportSources.Where(s => s.Id == source.Id)
                .ExecuteUpdateAsync(u => u.SetProperty(s => s.LastSuccessAt, DateTimeOffset.UtcNow.AddYears(-1)), Ct);
        }
        var sync = Assert.Single(await host.Host.Services.GetRequiredService<IHistorySync>().SyncItemsAsync([item.Id], Ct));
        scenario.Server.PlexTvDown = true;
        var listed = await host.ReadAsync<List<ImportAccountView>>(await host.SendAsync(HttpMethod.Get, $"/import/sources/{source.Id}/accounts"));

        Assert.Equal((ImportRunStatus.Succeeded, HistorySyncOutcome.Current), (run.Status, sync.Outcome));
        Assert.Equal([("1", 5L), ("2", 14L), ("3", 12L), ("6", 0L)], run.Report!.Libraries.Select(l => (l.SourceLibraryKey, l.Items)));
        Assert.Equal(
            [("1", SourceAccountAccess.Full), ("1001", SourceAccountAccess.Unavailable), ("1002", SourceAccountAccess.Unavailable), ("1003", SourceAccountAccess.Unavailable)],
            listed.OrderBy(a => a.SourceAccountKey, StringComparer.Ordinal).Select(a => (a.SourceAccountKey, a.Access)));
        Assert.Contains(scenario.Server.Requests, r => r.Token == PlexScenario.HomeToken);
        Assert.Contains(scenario.Server.Requests, r => r.Token == PlexScenario.FriendToken);
        Assert.Contains(scenario.Server.Requests, r => r.Path == "status/sessions");
        var logs = host.Host.Logs.RenderedWithProperties().ToList();
        Assert.Contains(logs, l => l.Contains(PlexSeams.PlexTvUnavailableLog, StringComparison.Ordinal));
        foreach (var token in new[] { PlexScenario.OwnerToken, PlexScenario.HomeToken, PlexScenario.FriendToken })
            Assert.DoesNotContain(logs, l => l.Contains(token, StringComparison.Ordinal));
    }
}
