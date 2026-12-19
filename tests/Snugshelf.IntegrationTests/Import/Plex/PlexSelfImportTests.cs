using System.Net;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Snugshelf.Core.Entities;
using Snugshelf.Core.Jobs;
using Snugshelf.Import.Plex;
using Snugshelf.Import.SelfImport;
using Snugshelf.Import.Tests.Plex;
using Snugshelf.Core.Data;
using Snugshelf.IntegrationTests.Database;
using Snugshelf.IntegrationTests.Metadata;
using Snugshelf.IntegrationTests.Postgres;
using Snugshelf.LibraryTypes.Video;

namespace Snugshelf.IntegrationTests.Import.Plex;

/// <summary>
/// Self-import (D155 (h), (p)) through the API against the fake Plex: PIN sign-in, servers with "configured", the watchlist
/// without a server, the server parts only on a configured server, playlists found again by import key, the token never
/// stored, a job without its token failing with <c>plex.token_expired</c>.
/// </summary>
public sealed class PlexSelfImportTests(PostgresFixture postgres)
{
    private const string UserToken = "synthetic-self-import-token-77";

    private const string OtherMachine = "0000000000000000000000000000000000000077";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    /// <summary>plex.tv, discover and metadata answers of the signed-in user (the owner of the scenario server).</summary>
    private static void SignedInUser(PlexScenario scenario, string pinState = "confirmed")
    {
        var s = scenario.Server;
        s.On(r => r.Host == PlexFakeServer.PlexTvHost && r.Path == "api/v2/pins" && r.Method == "POST"
            ? new PlexResponse(HttpStatusCode.Created, """{"id":4242,"code":"ABCD1234","expiresAt":"2099-01-01T00:00:00Z"}""") : null);
        s.On(r => r.Host == PlexFakeServer.PlexTvHost && r.Path == "api/v2/pins/4242"
            ? pinState switch
            {
                "confirmed" => new PlexResponse(HttpStatusCode.OK, $$"""{"id":4242,"code":"ABCD1234","authToken":"{{UserToken}}","expiresAt":"2099-01-01T00:00:00Z"}"""),
                "pending" => new PlexResponse(HttpStatusCode.OK, """{"id":4242,"code":"ABCD1234","authToken":null,"expiresAt":"2099-01-01T00:00:00Z"}"""),
                _ => new PlexResponse(HttpStatusCode.NotFound, ""),
            }
            : null);
        s.On(r => r.Host == PlexFakeServer.PlexTvHost && r.Path == "api/v2/user" && r.Token == UserToken
            ? new PlexResponse(HttpStatusCode.OK, """{"id":1,"uuid":"owner-uuid","title":"Besitzer"}""") : null);
        s.On(r => r.Host == PlexFakeServer.PlexTvHost && r.Path == "api/v2/resources" && r.Token == UserToken
            ? new PlexResponse(HttpStatusCode.OK, $$"""
                [{"name":"Wohnzimmer","clientIdentifier":"{{PlexScenario.MachineIdentifier}}","provides":"server","owned":true,"accessToken":"{{PlexScenario.OwnerToken}}"},
                 {"name":"Anderswo","clientIdentifier":"{{OtherMachine}}","provides":"server","owned":false,"accessToken":"x"},
                 {"name":"Handy","clientIdentifier":"phone","provides":"player","owned":true}]
                """) : null);
        s.On(r => r.Host == "discover.provider.plex.tv" && r.Path == "library/sections/watchlist/all" && r.Token == UserToken
            ? new PlexResponse(HttpStatusCode.OK, """{"MediaContainer":{"totalSize":3,"Metadata":[{"ratingKey":"w-local","type":"movie","watchlistedAt":1700000000},{"ratingKey":"w-wish","type":"movie"},{"ratingKey":"w-none","type":"movie"}]}}""")
            : null);
        s.On(r => r.Host == "metadata.provider.plex.tv" && r.Path == "library/metadata/w-local"
            ? new PlexResponse(HttpStatusCode.OK, """{"MediaContainer":{"Metadata":[{"type":"movie","title":"Leuchtturm","year":2001,"Guid":[{"id":"tmdb://5501"}]}]}}""") : null);
        s.On(r => r.Host == "metadata.provider.plex.tv" && r.Path == "library/metadata/w-wish"
            ? new PlexResponse(HttpStatusCode.OK, """{"MediaContainer":{"Metadata":[{"type":"movie","title":"Fernweh","year":2024,"Guid":[{"id":"tmdb://5502"}]}]}}""") : null);
        s.On(r => r.Host == "metadata.provider.plex.tv" && r.Path == "library/metadata/w-none"
            ? new PlexResponse(HttpStatusCode.OK, """{"MediaContainer":{"Metadata":[{"type":"movie","title":"Ohne","Guid":[{"id":"imdb://tt0000001"}]}]}}""") : null);
    }

    private static async Task<string> SignInAsync(ItemHost host, Guid userId)
    {
        var pin = await host.ReadAsync<JsonObject>(await host.SendAsync(HttpMethod.Post, "/self-import/plex/pins", null, userId));
        Assert.Equal("ABCD1234", (string?)pin["code"]);
        Assert.Contains("code=ABCD1234", (string)pin["authUrl"]!, StringComparison.Ordinal);
        var status = await host.ReadAsync<JsonObject>(await host.SendAsync(HttpMethod.Get, $"/self-import/plex/pins/{pin["pinId"]}", null, userId));
        Assert.Equal("signedIn", (string?)status["state"]);
        return (string)status["session"]!;
    }

    private static async Task<HttpResponseMessage> StartAsync(ItemHost host, Guid userId, string session, string[] parts, string? machine = null) =>
        await host.SendAsync(HttpMethod.Post, "/self-import/plex/jobs", new { session, parts, machineIdentifier = machine }, userId);

    private static async Task<JsonObject> RunAsync(ItemHost host, Guid userId, string session, string[] parts, string? machine = null, JobState expected = JobState.Succeeded)
    {
        var accepted = await host.ReadAsync<JsonObject>(await StartAsync(host, userId, session, parts, machine), HttpStatusCode.Accepted);
        var jobId = Guid.Parse((string)accepted["jobId"]!);
        await host.WaitForJobAsync(jobId, expected);
        return await host.ReadAsync<JsonObject>(await host.SendAsync(HttpMethod.Get, $"/self-import/jobs/{jobId}", null, userId));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Without_a_configured_server_the_watchlist_imports_and_the_server_parts_are_refused(DatabaseKind kind)
    {
        var scenario = new PlexScenario();
        SignedInUser(scenario);
        await using var host = await ItemHost.StartAsync(kind, postgres, s =>
            s.AddHttpClient(PlexSource.HttpClientName).ConfigurePrimaryHttpMessageHandler(scenario.Server.CreateHandler));
        var library = await host.CreateLibraryAsync("Filme", ItemHost.Movies, host.Folder("movies"));
        var local = await host.AddItemAsync(library.Id, VideoKinds.Movie, "Leuchtturm");
        await using (var db = await host.ContextAsync())
        {
            db.ExternalIds.Add(new ExternalId { ItemId = local.Id, Provider = "tmdb", Value = "5501" });
            await db.SaveChangesAsync(Ct);
        }
        var user = host.AdminId;
        var session = await SignInAsync(host, user);

        var servers = await host.ReadAsync<List<SelfImportServerView>>(await host.SendAsync(HttpMethod.Get, $"/self-import/plex/sessions/{session}/servers", null, user));
        Assert.Equal([("Anderswo", false), ("Wohnzimmer", false)], servers.Select(s => (s.Name, s.Configured)));

        using (var watched = await StartAsync(host, user, session, ["watchlist", "watched"]))
            Assert.Equal((HttpStatusCode.BadRequest, PlexErrors.ServerNotConfigured), (watched.StatusCode, await ItemHost.CodeAsync(watched)));
        using (var notConfigured = await StartAsync(host, user, session, ["ratings"], PlexScenario.MachineIdentifier))
            Assert.Equal((HttpStatusCode.BadRequest, PlexErrors.ServerNotConfigured), (notConfigured.StatusCode, await ItemHost.CodeAsync(notConfigured)));

        var job = await RunAsync(host, user, session, ["watchlist"]);

        var result = job["result"]!.AsObject();
        Assert.Equal((1, 1, 1, 0), ((long)result["self.watchlist-on-shelf"]!, (long)result["self.watchlist-wishes"]!, (long)result["self.watchlist-skipped"]!,
            (long)result["self.watchlist-private"]!));
        await using (var db = await host.ContextAsync())
        {
            var state = await db.UserItemStates.AsNoTracking().SingleAsync(s => s.UserId == user && s.ItemId == local.Id, Ct);
            Assert.Equal(DateTimeOffset.FromUnixTimeSeconds(1_700_000_000), state.WatchlistAddedAt);
            var wish = await db.WatchlistWishes.AsNoTracking().SingleAsync(w => w.UserId == user, Ct);
            Assert.Equal(("5502", "Fernweh", 2024, DiscoverKind.Movie), (wish.CatalogueKey, wish.Title, wish.Year, wish.Kind));
        }

        // The session was used up by the job; a second sign-in imports again without a duplicate.
        using (var reused = await StartAsync(host, user, session, ["watchlist"]))
            Assert.Equal((HttpStatusCode.BadRequest, PlexErrors.TokenExpired), (reused.StatusCode, await ItemHost.CodeAsync(reused)));
        var again = await RunAsync(host, user, await SignInAsync(host, user), ["watchlist"]);
        Assert.Equal((0, 0, 2), ((long)again["result"]!["self.watchlist-on-shelf"]!, (long)again["result"]!["self.watchlist-wishes"]!,
            (long)again["result"]!["self.watchlist-unchanged"]!));
        await using (var db = await host.ContextAsync())
        {
            Assert.Equal(1, await db.WatchlistWishes.CountAsync(w => w.UserId == user, Ct));
            var jobs = await db.Jobs.AsNoTracking().Where(j => j.Kind == JobKinds.ImportRun).Select(j => j.Parameters + j.Result + j.Error).ToListAsync(Ct);
            Assert.All(jobs, j => Assert.DoesNotContain(UserToken, j, StringComparison.Ordinal));
        }
        Assert.DoesNotContain(host.Host.Logs.RenderedWithProperties(), l => l.Contains(UserToken, StringComparison.Ordinal));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Playlists_of_a_configured_server_are_imported_once_and_updated_on_repeat(DatabaseKind kind)
    {
        var scenario = new PlexScenario(realLibrary: true);
        SignedInUser(scenario);
        var entries = new List<string> { "plex://1000000", "plex://1000004", "plex://unknown" };
        scenario.Server.On(r => r.Host == PlexFakeServer.Url.Host && r.Token == PlexScenario.OwnerToken && r.Path == "playlists"
            ? new PlexResponse(HttpStatusCode.OK, """{"MediaContainer":{"Metadata":[{"ratingKey":"900","title":"Abendprogramm"}]}}""") : null);
        scenario.Server.On(r => r.Host == PlexFakeServer.Url.Host && r.Token == PlexScenario.OwnerToken && r.Path == "playlists/900/items"
            ? new PlexResponse(HttpStatusCode.OK, new JsonObject
            {
                ["MediaContainer"] = new JsonObject
                {
                    ["Metadata"] = new JsonArray([.. entries.Select((g, i) => (JsonNode)new JsonObject
                    {
                        ["ratingKey"] = (9000 + i).ToString(System.Globalization.CultureInfo.InvariantCulture), ["guid"] = g, ["librarySectionID"] = 1, ["type"] = "movie",
                    })]),
                },
            }.ToJsonString()) : null);
        var (host, source) = await PlexExitCriterionTests.StartAsync(kind, postgres, scenario, scenario.Server.CreateHandler);
        await using var _ = host;
        var user = host.AdminId;

        var session = await SignInAsync(host, user);
        var servers = await host.ReadAsync<List<SelfImportServerView>>(await host.SendAsync(HttpMethod.Get, $"/self-import/plex/sessions/{session}/servers", null, user));
        Assert.Equal(source.Id, servers.Single(s => s.MachineIdentifier == PlexScenario.MachineIdentifier).ImportSourceId);
        var first = await RunAsync(host, user, session, ["playlists"], PlexScenario.MachineIdentifier);
        Assert.Equal((1, 2, 1), ((long)first["result"]!["self.playlists"]!, (long)first["result"]!["self.playlist-entries"]!, (long)first["result"]!["self.playlist-unmatched"]!));

        List<Guid> firstItems;
        await using (var db = await host.ContextAsync())
        {
            firstItems = await db.PlaylistEntries.AsNoTracking().OrderBy(e => e.Position).Select(e => e.ItemId).ToListAsync(Ct);
        }
        Assert.Equal(2, firstItems.Distinct().Count());

        entries.RemoveAt(0);
        await RunAsync(host, user, await SignInAsync(host, user), ["playlists"], PlexScenario.MachineIdentifier);

        await using var after = await host.ContextAsync();
        var playlist = await after.Playlists.AsNoTracking().SingleAsync(p => p.UserId == user, Ct);
        Assert.Equal(("Abendprogramm", $"plex:{PlexScenario.MachineIdentifier}:900"), (playlist.Name, playlist.ImportKey));
        var items = await after.PlaylistEntries.AsNoTracking().Where(e => e.PlaylistId == playlist.Id).OrderBy(e => e.Position).Select(e => e.ItemId).ToListAsync(Ct);
        Assert.Equal([firstItems[1]], items);
        Assert.False(await after.ImportRuns.AnyAsync(Ct));
    }

    /// <summary>
    /// Own state of the recorded owner listing (<c>real-anonymized/linux-*-owner.json</c>): 1000024 watched with rating 8,
    /// 1000016 rated 6 only, 1000087 in progress at 1,760,000 ms with one play, plus the other rated titles.
    /// </summary>
    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Watched_state_position_and_rating_land_in_the_signed_in_user_filtered_to_the_chosen_parts(DatabaseKind kind)
    {
        var scenario = new PlexScenario(realLibrary: true);
        SignedInUser(scenario);
        scenario.ExtraHistory.Add(new JsonObject
        {
            ["historyKey"] = "/status/sessions/history/99001", ["ratingKey"] = "13829", ["librarySectionID"] = "2", ["type"] = "episode",
            ["viewedAt"] = 1_760_944_070, ["accountID"] = 1,
        });
        var (host, source) = await PlexExitCriterionTests.StartAsync(kind, postgres, scenario, scenario.Server.CreateHandler);
        await using var _ = host;
        var watchedOnly = await host.AddUserAsync();
        var ratingsOnly = await host.AddUserAsync();
        var both = await host.AddUserAsync();
        var bystander = await host.AddUserAsync();

        foreach (var (user, parts) in new[] { (watchedOnly, new[] { "watched" }), (ratingsOnly, ["ratings"]), (both, ["watched", "ratings"]) })
        {
            await using (var db = await host.ContextAsync())
                await db.ImportAccountMaps.Where(m => m.ImportSourceId == source.Id).ExecuteDeleteAsync(Ct);
            await RunAsync(host, user, await SignInAsync(host, user), parts, PlexScenario.MachineIdentifier);
        }

        await using var read = await host.ContextAsync();
        var items = await read.ImportSourceItems.AsNoTracking().Where(s => s.ImportSourceId == source.Id && s.ItemId != null)
            .ToDictionaryAsync(s => s.SourceItemKey, s => s.ItemId!.Value, Ct);
        var rows = await read.UserItemStates.AsNoTracking().ToListAsync(Ct);
        (bool Watched, long Position, int? Rating) State(Guid user, string sourceItemKey) =>
            rows.Where(s => s.UserId == user && s.ItemId == items[sourceItemKey]).Select(s => (s.Watched, s.PositionTicks, s.Rating)).Single();
        var inProgress = TimeSpan.FromMilliseconds(1_760_000).Ticks;

        Assert.DoesNotContain(rows, s => s.UserId == host.AdminId || s.UserId == bystander);

        Assert.Equal((true, 0L, (int?)null), State(watchedOnly, "1:plex://1000024"));
        Assert.Equal((false, inProgress, (int?)null), State(watchedOnly, "2:plex://1000087"));
        Assert.DoesNotContain(rows, s => s.UserId == watchedOnly && s.Rating != null);

        var rated = new Dictionary<string, int>
        {
            ["1:plex://1000016"] = 60,
            ["1:plex://1000020"] = 70,
            ["1:plex://1000024"] = 80,
            ["1:plex://1000028"] = 10,
            ["2:plex://1000103"] = 100,
            ["2:plex://1000107"] = 90,
            ["2:plex://1000111"] = 100,
            ["2:plex://1000115"] = 100,
        };
        Assert.Equal(rated.Values.Select(r => (false, 0L, (int?)r)), rated.Keys.Select(k => State(ratingsOnly, k)));
        Assert.Equal(rated.Keys.Select(k => items[k]).Order(), rows.Where(s => s.UserId == ratingsOnly).Select(s => s.ItemId).Order());

        Assert.Equal((true, 0L, (int?)80), State(both, "1:plex://1000024"));
        Assert.Equal((false, 0L, (int?)60), State(both, "1:plex://1000016"));
        Assert.Equal((false, inProgress, (int?)null), State(both, "2:plex://1000087"));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task A_job_whose_token_is_gone_fails_with_token_expired(DatabaseKind kind)
    {
        var scenario = new PlexScenario();
        SignedInUser(scenario);
        await using var host = await ItemHost.StartAsync(kind, postgres, s =>
            s.AddHttpClient(PlexSource.HttpClientName).ConfigurePrimaryHttpMessageHandler(scenario.Server.CreateHandler));
        var parameters = new Snugshelf.Import.Runs.ImportRunJobParameters(DryRun: false, Watchlist: false,
            Self: new SelfImportJobParameters(host.AdminId, PlexSource.Type, "0123456789abcdef0123456789abcdef", [SelfImportPart.Watchlist], null));

        var job = await host.Host.Services.GetRequiredService<IJobScheduler>().EnqueueAsync(JobRequest.Create(JobKinds.ImportRun, null, null, parameters), Ct);

        var row = await host.WaitForJobAsync(job.JobId, JobState.Failed);
        Assert.Equal(PlexErrors.TokenExpired, row.Error);
        var view = await host.ReadAsync<JsonObject>(await host.SendAsync(HttpMethod.Get, $"/self-import/jobs/{job.JobId}"));
        Assert.Equal((PlexErrors.TokenExpired, "failed"), ((string?)view["errorCode"], (string?)view["state"]));
        var stranger = await host.AddUserAsync();
        using var foreign = await host.SendAsync(HttpMethod.Get, $"/self-import/jobs/{job.JobId}", null, stranger);
        Assert.Equal(HttpStatusCode.NotFound, foreign.StatusCode);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task A_pending_or_expired_pin_gives_its_state_and_a_foreign_pin_is_unknown(DatabaseKind kind)
    {
        var scenario = new PlexScenario();
        SignedInUser(scenario, "pending");
        await using var host = await ItemHost.StartAsync(kind, postgres, s =>
            s.AddHttpClient(PlexSource.HttpClientName).ConfigurePrimaryHttpMessageHandler(scenario.Server.CreateHandler));
        var user = host.AdminId;
        var stranger = await host.AddUserAsync();
        await host.ReadAsync<JsonObject>(await host.SendAsync(HttpMethod.Post, "/self-import/plex/pins", null, user));

        var pending = await host.ReadAsync<JsonObject>(await host.SendAsync(HttpMethod.Get, "/self-import/plex/pins/4242", null, user));
        using var foreign = await host.SendAsync(HttpMethod.Get, "/self-import/plex/pins/4242", null, stranger);
        SignedInUser(scenario, "expired");
        var expired = await host.ReadAsync<JsonObject>(await host.SendAsync(HttpMethod.Get, "/self-import/plex/pins/4242", null, user));
        using var gone = await host.SendAsync(HttpMethod.Get, "/self-import/plex/pins/4242", null, user);

        Assert.Equal(("pending", null), ((string?)pending["state"], (string?)pending["session"]));
        Assert.Equal((HttpStatusCode.NotFound, PlexErrors.SessionNotFound), (foreign.StatusCode, await ItemHost.CodeAsync(foreign)));
        Assert.Equal("expired", (string?)expired["state"]);
        Assert.Equal(HttpStatusCode.NotFound, gone.StatusCode);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Each_database_gets_its_own_client_identifier_and_keeps_it(DatabaseKind kind)
    {
        await using var first = await ItemHost.StartAsync(kind, postgres);
        await using var second = await ItemHost.StartAsync(kind, postgres);

        var a = await first.Host.Services.GetRequiredService<PlexClientIdentity>().GetAsync(Ct);
        var again = await new PlexClientIdentity(first.Host.Services.GetRequiredService<IDbContextFactory<Snugshelf.Data.SnugshelfDbContext>>()).GetAsync(Ct);
        var b = await second.Host.Services.GetRequiredService<PlexClientIdentity>().GetAsync(Ct);

        Assert.StartsWith("snugshelf-", a, StringComparison.Ordinal);
        Assert.Equal(a, again);
        Assert.NotEqual(a, b);
        await using var db = await first.ContextAsync();
        Assert.Equal(a, (await db.ServerSettings.AsNoTracking().SingleAsync(Ct)).PlexClientIdentifier);
    }
}
