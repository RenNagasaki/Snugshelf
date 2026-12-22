using Microsoft.Extensions.DependencyInjection;
using Snugshelf.Core.Data;
using Snugshelf.Core.Import;
using Snugshelf.Core.Import.Registry;
using Snugshelf.Import.Plex;
using Snugshelf.Import.Registries;
using Snugshelf.Import.Tests.Plex;
using Snugshelf.IntegrationTests.Metadata;
using Snugshelf.IntegrationTests.Postgres;

namespace Snugshelf.IntegrationTests.Import.Plex;

/// <summary>
/// Review M3.5 M-8: Mit echtem Host (Serilog, <c>IHttpClientFactory</c>-Logs) und dem Fake-Plex laufen Test, Accounts,
/// Items und States einmal durch. Kein Token (Owner, aus <c>shared_servers</c>) steht in einem Log-Ereignis oder einer Eigenschaft.
/// </summary>
public sealed class PlexTokenLogTests(PostgresFixture postgres)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task No_token_reaches_the_log_during_a_full_read()
    {
        var scenario = new PlexScenario();
        await using var host = await ItemHost.StartAsync(DatabaseKind.Sqlite, postgres, s =>
            s.AddHttpClient(PlexSource.HttpClientName).ConfigurePrimaryHttpMessageHandler(scenario.Server.CreateHandler));
        var snapshot = await host.Host.Services.GetRequiredService<IImportSourceSnapshots>().TakeAsync(Ct);
        Assert.True(host.Host.Services.GetRequiredService<IImportSources>().TryGet(PlexSource.Type, snapshot, out var handle));
        var source = handle.Source;
        var connection = scenario.Connection;

        var info = await source.TestAsync(connection, Ct);
        var items = 0;
        foreach (var library in info.Libraries)
        {
            await foreach (var _ in source.GetItemsAsync(connection, library, Ct))
                items++;
        }
        var plays = 0;
        await foreach (var account in source.GetAccountsAsync(connection, Ct))
        {
            await foreach (var state in source.GetStatesAsync(connection, account, new StateQuery([.. info.Libraries.Select(l => l.Key)], Counters: new SourceReadCounters()), Ct))
                plays += state.Plays.Count;
        }
        // Wer läuft, holt auch die Tokens aus plex.tv (sonst prüfte der Test die Home-Tokens nicht).
        await source.GetActiveSessionsAsync(connection, Ct);
        scenario.Server.PlexTvDown = true;
        await foreach (var _ in source.GetAccountsAsync(connection, Ct))
        {
        }

        Assert.Equal(36, plays);
        Assert.True(items > 0);
        Assert.Contains(scenario.Server.Requests, r => r.Token == PlexScenario.HomeToken);
        Assert.Contains(scenario.Server.Requests, r => r.Token == PlexScenario.FriendToken);
        var logs = host.Host.Logs.RenderedWithProperties().ToList();
        // Die Request-Logs von IHttpClientFactory sind dabei (sonst wäre der Test leer), der Hinweis zu plex.tv auch.
        Assert.Contains(logs, l => l.Contains("plex.test", StringComparison.Ordinal) && l.Contains(PlexSource.HttpClientName, StringComparison.Ordinal));
        Assert.Contains(logs, l => l.Contains("plex.tv did not give the server tokens", StringComparison.Ordinal));
        foreach (var token in new[] { PlexScenario.OwnerToken, PlexScenario.HomeToken, PlexScenario.FriendToken })
            Assert.DoesNotContain(logs, l => l.Contains(token, StringComparison.Ordinal));
    }
}
