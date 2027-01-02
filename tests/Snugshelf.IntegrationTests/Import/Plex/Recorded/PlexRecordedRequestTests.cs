using System.Net;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Snugshelf.Core.Data;
using Snugshelf.Core.Entities;
using Snugshelf.Core.Import;
using Snugshelf.Import;
using Snugshelf.IntegrationTests.Avatars;
using Snugshelf.IntegrationTests.Database;
using Snugshelf.IntegrationTests.Metadata;
using Snugshelf.IntegrationTests.Postgres;
using Snugshelf.IntegrationTests.Scanning;
using Snugshelf.Scanning.Probing;
using Snugshelf.Tests.Shared.Plex;

namespace Snugshelf.IntegrationTests.Import.Plex.Recorded;

/// <summary>
/// The recorded request sequences (<see cref="PlexRecording"/>) of every flow that talks to Plex or plex.tv. They stay
/// equal wherever the Plex code lives. Each flow also checks what it stored, so an empty answer cannot pass.
/// </summary>
public sealed class PlexRecordedRequestTests(PostgresFixture postgres)
{
    /// <summary>One more play than a page of the history holds, all on a film the libraries do not have.</summary>
    private const int LongHistory = 501;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    /// <summary>
    /// The scene of the watchlist run with a history of two pages, an own watchlist of two pages, a friend's watchlist of
    /// two GraphQL pages and the friend's picture.
    /// </summary>
    private static PlexScenario Scenario()
    {
        var scenario = PlexWatchlistRunTests.Scenario();
        for (var i = 0; i < LongHistory; i++)
        {
            scenario.ExtraHistory.Add(new JsonObject
            {
                ["historyKey"] = $"/status/sessions/history/{80_000 + i}", ["ratingKey"] = "76197", ["librarySectionID"] = "1", ["type"] = "movie",
                ["viewedAt"] = 1_750_000_000 + (i * 86_400), ["accountID"] = 1,
            });
        }
        var s = scenario.Server;
        s.On(r => r.Host == "discover.provider.plex.tv" && r.Path == "library/sections/watchlist/all" && r.Token == PlexScenario.OwnerToken
            ? new PlexResponse(HttpStatusCode.OK, new JsonObject
            {
                ["MediaContainer"] = new JsonObject
                {
                    ["Metadata"] = new JsonArray([.. Enumerable.Range(0, 101).Select(i => (JsonNode)new JsonObject { ["ratingKey"] = i == 100 ? "w-none" : "w-a", ["type"] = "movie" })]),
                },
            }.ToJsonString())
            : null);
        s.On(r => r.Host == "community.plex.tv" && r.Body!.Contains("\"friend-uuid\"", StringComparison.Ordinal)
            ? new PlexResponse(HttpStatusCode.OK, r.Body.Contains("\"after\":\"cursor-1\"", StringComparison.Ordinal)
                ? """{"data":{"user":{"watchlist":{"nodes":[{"id":"w-b","type":"SHOW"}],"pageInfo":{"hasNextPage":false}}}}}"""
                : """{"data":{"user":{"watchlist":{"nodes":[{"id":"w-a","type":"MOVIE"}],"pageInfo":{"hasNextPage":true,"endCursor":"cursor-1"}}}}}""")
            : null);
        s.On(r => r.Host == PlexFakeServer.PlexTvHost && r.Path == "api/v2/friends"
            ? new PlexResponse(HttpStatusCode.OK, """[{"id":1002,"uuid":"friend-uuid","title":"Freundin","thumb":"https://plex.tv/users/friend/avatar.png"}]""") : null);
        s.On(r => r.Host == PlexFakeServer.PlexTvHost && r.Path == "users/friend/avatar.png"
            ? new PlexResponse(HttpStatusCode.OK, Convert.ToBase64String(AvatarFixtures.Png), "image/png") : null);
        return scenario;
    }

    private static Func<HttpMessageHandler> Handler(PlexScenario scenario) =>
        () => new PlexAccountInvitationTests.Base64Images(scenario.Server.CreateHandler());

    /// <summary>The source with the libraries 1 to 3; only 3 is shared with the friend.</summary>
    private async Task<(ItemHost Host, ImportSourceView Source)> StartAsync(DatabaseKind kind, PlexScenario scenario)
    {
        var (host, source) = await PlexExitCriterionTests.StartAsync(kind, postgres, scenario, Handler(scenario));
        var shows = source.Libraries.Single(l => l.SourceLibraryKey == "2").LibraryId;
        Assert.Equal(HttpStatusCode.OK, (await host.SendAsync(HttpMethod.Put, $"/import/sources/{source.Id}", new
        {
            libraries = source.Libraries.Append(new ImportSourceLibraryView("3", shows)),
        })).StatusCode);
        return (host, source);
    }

    private static async Task MapAsync(ItemHost host, Guid sourceId, params (string Account, Guid User)[] accounts) =>
        Assert.Equal(HttpStatusCode.OK, (await host.SendAsync(HttpMethod.Put, $"/import/sources/{sourceId}/accounts",
            new { accounts = accounts.Select(a => new { sourceAccountKey = a.Account, userId = (Guid?)a.User }) })).StatusCode);

    private static async Task<HistorySyncResult> SyncAsync(ItemHost host, Guid sourceId, params string[] sourceItemKeys)
    {
        List<Guid> items;
        await using (var db = await host.ContextAsync())
        {
            items = await db.ImportSourceItems.Where(s => s.ImportSourceId == sourceId && s.ItemId != null && sourceItemKeys.Contains(s.SourceItemKey))
                .Select(s => s.ItemId!.Value).ToListAsync(Ct);
            Assert.Equal(sourceItemKeys.Length, items.Count);
            await db.ImportSources.Where(s => s.Id == sourceId).ExecuteUpdateAsync(u => u.SetProperty(s => s.LastSuccessAt, DateTimeOffset.UtcNow.AddYears(-1)), Ct);
        }
        return Assert.Single(await host.Host.Services.GetRequiredService<IHistorySync>().SyncItemsAsync(items, Ct));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Setup_admin_run_with_watchlists_second_run_and_history_sync(DatabaseKind kind)
    {
        var scenario = Scenario();
        var (host, source) = await StartAsync(kind, scenario);
        try
        {
            var (friend, home) = (await host.AddUserAsync(), await host.AddUserAsync());
            await MapAsync(host, source.Id, (PlexScenario.OwnerAccountKey, host.AdminId), ("1002", friend), ("1001", home));
            Assert.Equal(HttpStatusCode.OK, (await host.SendAsync(HttpMethod.Post, $"/import/sources/{source.Id}/test")).StatusCode);
            await PlexRecording.AssertAsync("source-setup", scenario.Server, null, Ct);

            var first = await PlexExitCriterionTests.RunAsync(host, source.Id);
            await PlexRecording.AssertAsync("admin-run-with-watchlists", scenario.Server, null, Ct);
            Assert.Equal((ImportRunStatus.Succeeded, 3L, (string?)null), (first.Status, first.Report!.Watchlist!.Wishes, first.Report.Watchlist.Error));
            Assert.Equal(["1", "1001", "1002"], first.Report.Users.Select(u => u.SourceAccountKey).Order(StringComparer.Ordinal));

            var second = await PlexExitCriterionTests.RunAsync(host, source.Id);
            await PlexRecording.AssertAsync("second-admin-run", scenario.Server, null, Ct);
            Assert.All(second.Report!.Users, u => Assert.Equal((0L, 0L), (u.Imported, u.Plays)));

            Assert.Equal(HttpStatusCode.OK, (await host.SendAsync(HttpMethod.Put, $"/import/sources/{source.Id}", new { parallelMode = true })).StatusCode);
            string[] items = ["1:plex://1000024", "2:plex://1000087"];
            Assert.Equal(HistorySyncOutcome.Current, (await SyncAsync(host, source.Id, items)).Outcome);
            await PlexRecording.AssertAsync("history-sync", scenario.Server, null, Ct);

            host = await host.RestartAsync(s =>
            {
                s.AddSingleton<IMediaProbe>(new FakeProbe());
                PlexSeams.Use(s, Handler(scenario));
            });
            Assert.Equal(HistorySyncOutcome.Current, (await SyncAsync(host, source.Id, items)).Outcome);
            await PlexRecording.AssertAsync("history-sync-after-restart", scenario.Server, null, Ct);
        }
        finally
        {
            await host.DisposeAsync();
        }
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Invitation_with_name_and_picture(DatabaseKind kind)
    {
        var scenario = Scenario();
        var (host, source) = await StartAsync(kind, scenario);
        await using var _ = host;
        scenario.Server.Requests.Clear();

        Assert.Equal(HttpStatusCode.Created, (await host.SendAsync(HttpMethod.Post, $"/import/sources/{source.Id}/accounts/1002/invite")).StatusCode);

        await PlexRecording.AssertAsync("invitation", scenario.Server, null, Ct);
        await using var db = await host.ContextAsync();
        var invitation = await db.Invitations.AsNoTracking().SingleAsync(Ct);
        Assert.Equal("Freundin", invitation.PresetName);
        Assert.StartsWith($"invite-{invitation.Id}-", invitation.PresetAvatarFile, StringComparison.Ordinal);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Self_import_with_every_part(DatabaseKind kind)
    {
        var scenario = Scenario();
        PlexSelfImportTests.SignedInUser(scenario);
        PlexSelfImportTests.Playlist(scenario, ["plex://1000000", "plex://1000004", "plex://unknown"]);
        var (host, _) = await StartAsync(kind, scenario);
        await using var running = host;
        scenario.Server.Requests.Clear();
        var user = host.AdminId;

        var session = await PlexSelfImportTests.SignInAsync(host, user);
        Assert.Equal(HttpStatusCode.OK, (await host.SendAsync(HttpMethod.Get, $"/self-import/plex/sessions/{session}/servers", null, user)).StatusCode);
        var job = await PlexSelfImportTests.RunAsync(host, user, session, ["watchlist", "playlists", "watched", "ratings"], PlexScenario.MachineIdentifier);

        await using var db = await host.ContextAsync();
        await PlexRecording.AssertAsync("self-import", scenario.Server, await PlexSeams.StoredClientIdentifierAsync(db, Ct), Ct);
        var result = job["result"]!;
        Assert.Equal((2L, 1L, 2L), ((long)result["self.watchlist-wishes"]!, (long)result["self.playlists"]!, (long)result["self.playlist-entries"]!));
        Assert.True((long)result["self.imported"]! > 0, result.ToJsonString());
    }
}
