using System.Net;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Snugshelf.Core.Data;
using Snugshelf.Core.Entities;
using Snugshelf.Core.Import;
using Snugshelf.Core.Jobs;
using Snugshelf.IntegrationTests.Database;
using Snugshelf.IntegrationTests.Metadata;
using Snugshelf.IntegrationTests.Postgres;
using Snugshelf.IntegrationTests.Scanning;
using Snugshelf.Scanning.Probing;
using Snugshelf.Server.Addons;
using Snugshelf.Server.Tests;

namespace Snugshelf.IntegrationTests.Addons;

/// <summary>
/// <c>fullimport</c> of <c>Fixtures.Full</c> end to end over HTTP with <c>Fixtures.Library</c> loaded (so <c>bookdb</c> is a
/// catalogue provider): a source of type <c>org.example.full:fullimport</c> against scanned movies and shows libraries whose
/// files sit at the fixture paths below the media root (mapping <c>/fullimport</c>), test, accounts, two runs, the watchlist
/// wish, the invitation preset, the history sync and a self-import on the configured server (acceptance criterion 6 of plan
/// <c>m8-ext-import-feeds</c>). Both providers.
/// </summary>
public sealed class ImportSourceTests(PostgresFixture postgres)
{
    private const string FullType = "org.example.full:fullimport";
    private const string SelfRoute = "/self-import/org.example.full%3Afullimport";
    private const string Server = "fullimport-server";

    private static readonly DateTimeOffset PlayedAt = new(2024, 5, 1, 20, 0, 0, TimeSpan.Zero);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private sealed record Scene(ItemHost Host, Guid Movies, Guid Shows, Guid SourceId, IReadOnlyDictionary<string, Guid> Items) : IAsyncDisposable
    {
        public ValueTask DisposeAsync() => Host.DisposeAsync();
    }

    private static readonly string[] MovieFiles =
    [
        "movies/Pocket Guide (2010)/Pocket Guide (2010).mkv",
        "movies/Quiet Harbour (2004)/Quiet Harbour (2004).mkv",
    ];

    private static readonly string[] EpisodeFiles =
    [
        "shows/The Long Road/Season 01/The Long Road - S01E01.mkv",
        "shows/The Long Road/Season 01/The Long Road - S01E02.mkv",
        "shows/The Long Road/Season 01/The Long Road - S01E03.mkv",
    ];

    /// <summary>The fixture item key of every local file (Lost Reel has none).</summary>
    private static readonly Dictionary<string, string> KeyOfFile = new(StringComparer.Ordinal)
    {
        [MovieFiles[0]] = "1:pocket-guide",
        [MovieFiles[1]] = "1:quiet-harbour",
        [EpisodeFiles[0]] = "2:long-road:s01e01",
        [EpisodeFiles[1]] = "2:long-road:s01e02",
        [EpisodeFiles[2]] = "2:long-road:s01e03",
    };

    /// <summary>
    /// Both fixtures, the files at the fixture paths, both libraries scanned, and a <c>fullimport</c> source in parallel mode
    /// (one hour age) mapping library 1 onto movies and 2 onto shows. <see cref="Scene.Items"/>: fixture key to local item.
    /// </summary>
    private static async Task<Scene> StartAsync(DatabaseKind kind, PostgresFixture postgres, TimeProvider? time = null)
    {
        var db = await TestDatabase.CreateAsync(kind, postgres, Ct);
        await AddonFixtures.InstallAsync(db, AddonFixture.Library);
        await AddonFixtures.InstallAsync(db, AddonFixture.Full);
        var host = await AddonFixtures.StartAsync(db, s =>
        {
            s.AddSingleton<IMediaProbe>(new FakeProbe());
            if (time is not null)
                s.AddSingleton(time);
        }, ("Library:FileWatcher", "false"));
        try
        {
            var root = Path.Combine(db.Root, "media");
            foreach (var file in MovieFiles.Concat(EpisodeFiles))
            {
                var local = Path.Combine(root, file.Replace('/', Path.DirectorySeparatorChar));
                Directory.CreateDirectory(Path.GetDirectoryName(local)!);
                await File.WriteAllTextAsync(local, "video", Ct);
            }
            var movies = await host.CreateLibraryAsync("Movies", ItemHost.Movies, host.Folder("movies"));
            var shows = await host.CreateLibraryAsync("Shows", ItemHost.Shows, host.Folder("shows"));
            foreach (var library in new[] { movies.Id, shows.Id })
                Assert.Equal(HttpStatusCode.Accepted, (await host.SendAsync(HttpMethod.Post, $"/libraries/{library}/scan")).StatusCode);
            await host.WaitForIdleAsync(JobKinds.Scan);

            Dictionary<string, Guid> items;
            await using (var context = await host.ContextAsync())
            {
                var files = await (from f in context.MediaFiles.AsNoTracking()
                                   join v in context.MediaVersions.AsNoTracking() on f.MediaVersionId equals v.Id
                                   select new { f.Path, v.ItemId }).ToListAsync(Ct);
                items = files.ToDictionary(f => KeyOfFile[Path.GetRelativePath(root, f.Path).Replace(Path.DirectorySeparatorChar, '/')], f => f.ItemId);
            }
            Assert.Equal(KeyOfFile.Values.Order(StringComparer.Ordinal), items.Keys.Order(StringComparer.Ordinal));

            var created = await host.ReadAsync<JsonObject>(await host.SendAsync(HttpMethod.Post, "/import/sources", new
            {
                type = FullType,
                name = "Full",
                url = "http://full.example.org",
                token = "secret",
                pathMappings = new[] { new { from = "/fullimport", to = root } },
                libraries = new[] { new { sourceLibraryKey = "1", libraryId = movies.Id }, new { sourceLibraryKey = "2", libraryId = shows.Id } },
                parallelMode = true,
                maxImportAgeHours = 1,
            }), HttpStatusCode.Created);
            Assert.Equal((FullType, Server, "posix", true, true),
                ((string)created["type"]!, (string)created["sourceInstanceKey"]!, (string)created["platform"]!, (bool)created["hasToken"]!, (bool)created["typeAvailable"]!));
            return new Scene(host, movies.Id, shows.Id, created["id"]!.GetValue<Guid>(), items);
        }
        catch
        {
            await host.DisposeAsync();
            throw;
        }
    }

    private static object State(string key, params (string SourceKey, DateTimeOffset At)[] plays) => new
    {
        sourceItemKey = key, watched = true, watchedAt = plays.Max(p => p.At), playCount = plays.Length, lastPlayedAt = plays.Max(p => p.At),
        positionTicks = 0, rating = (int?)null, plays = plays.Select(p => new { sourceKey = p.SourceKey, playedAt = p.At }).ToArray(),
    };

    private static async Task PutStatesAsync(ItemHost host, object body)
    {
        using var response = await host.FullAsync(HttpMethod.Put, "import/states", body);
        Assert.True(response.StatusCode == HttpStatusCode.NoContent, await response.Content.ReadAsStringAsync(Ct));
    }

    private static async Task<JsonObject> RunAsync(ItemHost host, Guid sourceId)
    {
        var accepted = await host.ReadAsync<JsonObject>(await host.SendAsync(HttpMethod.Post, "/import/runs",
            new { importSourceId = sourceId, dryRun = false, watchlist = true }), HttpStatusCode.Accepted);
        var jobId = accepted["jobId"]!.GetValue<Guid>();
        await host.WaitForJobAsync(jobId);
        var runs = await host.ReadAsync<JsonArray>(await host.SendAsync(HttpMethod.Get, $"/import/runs?importSourceId={sourceId}"));
        var runId = runs.Single(r => r!["jobId"]?.GetValue<Guid>() == jobId)!["id"]!.GetValue<Guid>();
        return await host.ReadAsync<JsonObject>(await host.SendAsync(HttpMethod.Get, $"/import/runs/{runId}"));
    }

    private static (long Matched, long Unmatched, long Conflicts) Libraries(JsonObject report)
    {
        var libraries = report["libraries"]!.AsArray();
        var items = libraries.Sum(l => (long)l!["items"]!);
        var unmatched = libraries.Sum(l => (long)l!["unmatched"]!);
        var conflicts = libraries.Sum(l => (long)l!["conflicts"]!);
        return (items - unmatched - conflicts, unmatched, conflicts);
    }

    private static (string Account, long Imported, long Unchanged, long Unmatched, long Plays) User(JsonObject report)
    {
        var user = Assert.Single(report["users"]!.AsArray())!;
        return ((string)user["sourceAccountKey"]!, (long)user["imported"]!, (long)user["unchanged"]!, (long)user["unmatched"]!, (long)user["plays"]!);
    }

    private static List<(string Account, string Name, string Access, bool Mapped, Guid? UserId, string Invitation)> Accounts(JsonArray accounts) =>
    [
        .. accounts.Select(a => ((string)a!["sourceAccountKey"]!, (string)a["name"]!, (string)a["access"]!, (bool)a["mapped"]!,
            a["userId"]?.GetValue<Guid>(), (string)a["invitation"]!)).OrderBy(a => a.Item1, StringComparer.Ordinal),
    ];

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task An_addon_source_tests_maps_runs_twice_imports_the_watchlist_invites_and_syncs_the_history(DatabaseKind kind)
    {
        await using var scene = await StartAsync(kind, postgres);
        var host = scene.Host;
        var admin = host.AdminId;
        var id = scene.SourceId;

        var tested = await host.ReadAsync<JsonObject>(await host.SendAsync(HttpMethod.Post, $"/import/sources/{id}/test"));
        Assert.Equal((Server, "1.0", "posix", true), ((string)tested["sourceInstanceKey"]!, (string?)tested["version"], (string)tested["platform"]!, (bool)tested["instanceMatches"]!));
        Assert.Equal(
            [("1", "Full movies", "movie", (Guid?)scene.Movies), ("2", "Full shows", "show", scene.Shows)],
            tested["libraries"]!.AsArray().Select(l => ((string)l!["key"]!, (string)l["name"]!, (string)l["kind"]!, l["mappedLibraryId"]?.GetValue<Guid>())));

        var listed = await host.ReadAsync<JsonArray>(await host.SendAsync(HttpMethod.Get, $"/import/sources/{id}/accounts"));
        Assert.Equal([("guest", "Guest", "full", false, (Guid?)null, "none"), ("owner", "Owner", "full", false, null, "none")], Accounts(listed));
        var mapped = await host.ReadAsync<JsonArray>(await host.SendAsync(HttpMethod.Put, $"/import/sources/{id}/accounts",
            new { accounts = new[] { new { sourceAccountKey = "owner", userId = (Guid?)admin } } }));
        Assert.Equal([("guest", "Guest", "full", false, (Guid?)null, "none"), ("owner", "Owner", "full", true, admin, "none")], Accounts(mapped));

        await PutStatesAsync(host, new
        {
            accounts = new Dictionary<string, object[]>
            {
                ["owner"] =
                [
                    State("1:pocket-guide", ("play-1", PlayedAt)),
                    State("1:quiet-harbour", ("play-2", PlayedAt.AddDays(1))),
                    State("2:long-road:s01e01", ("play-3", PlayedAt.AddDays(2))),
                    State("2:long-road:s01e02", ("play-4", PlayedAt.AddDays(3))),
                ],
            },
        });

        var first = await RunAsync(host, id);
        var second = await RunAsync(host, id);

        Assert.Equal(("succeeded", "succeeded"), ((string)first["status"]!, (string)second["status"]!));
        var report = first["report"]!.AsObject();
        Assert.Equal((5L, 1L, 0L), Libraries(report));
        Assert.Equal([("1", 3L, 1L), ("2", 3L, 0L)],
            report["libraries"]!.AsArray().Select(l => ((string)l!["sourceLibraryKey"]!, (long)l["items"]!, (long)l["unmatched"]!)));
        Assert.Equal([("1:lost-reel", "noMatch")],
            report["unmatchedItems"]!.AsArray().Select(u => ((string)u!["sourceItemKey"]!, (string)u["reason"]!)));
        Assert.Equal(("owner", 4L, 0L, 0L, 4L), User(report));
        var watchlist = report["watchlist"]!.AsObject();
        Assert.Equal((0L, 1L, 0L, 0L, (string?)null),
            ((long)watchlist["onShelf"]!, (long)watchlist["wishes"]!, (long)watchlist["unchanged"]!, (long)watchlist["skippedCount"]!, (string?)watchlist["error"]));
        var again = second["report"]!.AsObject();
        Assert.Equal((5L, 1L, 0L), Libraries(again));
        Assert.Equal(("owner", 0L, 4L, 0L, 0L), User(again));
        Assert.Equal((0L, 1L), ((long)again["watchlist"]!["wishes"]!, (long)again["watchlist"]!["unchanged"]!));

        await using (var db = await host.ContextAsync())
        {
            var stored = await db.ImportSourceItems.AsNoTracking().Where(s => s.ImportSourceId == id).ToListAsync(Ct);
            Assert.Equal(
                new[] { "1:pocket-guide", "1:quiet-harbour", "2:long-road:s01e01", "2:long-road:s01e02" }.Select(k => (k, ImportMatchStatus.Matched, (Guid?)scene.Items[k])),
                stored.OrderBy(s => s.SourceItemKey, StringComparer.Ordinal).Select(s => (s.SourceItemKey, s.Status, s.ItemId)));
            var events = await db.PlayEvents.AsNoTracking().Where(e => e.ImportSourceId == id).ToListAsync(Ct);
            Assert.Equal(
                [("play-1", admin, (Guid?)scene.Items["1:pocket-guide"], PlayedAt), ("play-2", admin, scene.Items["1:quiet-harbour"], PlayedAt.AddDays(1)),
                    ("play-3", admin, scene.Items["2:long-road:s01e01"], PlayedAt.AddDays(2)), ("play-4", admin, scene.Items["2:long-road:s01e02"], PlayedAt.AddDays(3))],
                events.OrderBy(e => e.SourceKey, StringComparer.Ordinal).Select(e => (e.SourceKey!, e.UserId, e.ItemId, e.PlayedAt)));
            var wish = await db.WatchlistWishes.AsNoTracking().SingleAsync(Ct);
            Assert.Equal((admin, DiscoverKind.Show, "bookdb", "harbour", "Harbour Tales", (int?)1999),
                (wish.UserId, wish.Kind, wish.CatalogueProvider, wish.CatalogueKey, wish.Title, wish.Year));
        }

        var invitation = await host.ReadAsync<JsonObject>(await host.SendAsync(HttpMethod.Post, $"/import/sources/{id}/accounts/guest/invite"), HttpStatusCode.Created);
        using (var mappedInvite = await host.SendAsync(HttpMethod.Post, $"/import/sources/{id}/accounts/owner/invite"))
            Assert.Equal((HttpStatusCode.Conflict, "import.account_mapped"), (mappedInvite.StatusCode, await ItemHost.CodeAsync(mappedInvite)));
        var invitationId = invitation["id"]!.GetValue<Guid>();
        Assert.Equal("user", (string)invitation["role"]!);
        await using (var db = await host.ContextAsync())
        {
            var row = await db.Invitations.AsNoTracking().SingleAsync(i => i.Id == invitationId, Ct);
            Assert.Equal(("Guest", (Guid?)id, "guest"), (row.PresetName, row.ImportSourceId, row.SourceAccountKey));
            Assert.StartsWith($"invite-{invitationId}-", row.PresetAvatarFile, StringComparison.Ordinal);
        }
        var invited = Accounts(await host.ReadAsync<JsonArray>(await host.SendAsync(HttpMethod.Get, $"/import/sources/{id}/accounts")));
        Assert.Equal([("guest", "pending"), ("owner", "none")], invited.Select(a => (a.Account, a.Invitation)));

        // The last success must be older than the source's one hour, else the sync answers Current without asking the source.
        await using (var db = await host.ContextAsync())
            await db.ImportSources.Where(s => s.Id == id).ExecuteUpdateAsync(u => u.SetProperty(s => s.LastSuccessAt, DateTimeOffset.UtcNow.AddHours(-2)), Ct);
        await PutStatesAsync(host, new
        {
            accounts = new Dictionary<string, object[]> { ["owner"] = [State("1:pocket-guide", ("play-1", PlayedAt), ("play-5", PlayedAt.AddDays(10)))] },
            sessions = new[] { new { accountKey = "owner", sourceItemKey = "1:pocket-guide", positionTicks = 600_000_000L } },
        });
        var pocketGuide = scene.Items["1:pocket-guide"];

        var synced = Assert.Single(await host.Host.Services.GetRequiredService<IHistorySync>().SyncItemsAsync([pocketGuide, scene.Items["1:quiet-harbour"]], Ct));

        Assert.Equal((id, HistorySyncOutcome.Current), (synced.ImportSourceId, synced.Outcome));
        Assert.Equal([new SourceActivityOnItem(pocketGuide, admin)], synced.Active);
        await using (var db = await host.ContextAsync())
        {
            Assert.Equal([("play-1", (Guid?)pocketGuide), ("play-5", pocketGuide)],
                (await db.PlayEvents.AsNoTracking().Where(e => e.ImportSourceId == id && e.ItemId == pocketGuide).ToListAsync(Ct))
                    .OrderBy(e => e.SourceKey, StringComparer.Ordinal).Select(e => (e.SourceKey!, e.ItemId)));
            Assert.Equal(5, await db.PlayEvents.CountAsync(e => e.ImportSourceId == id, Ct));
            Assert.Equal(2, (await db.UserItemStates.AsNoTracking().SingleAsync(s => s.UserId == admin && s.ItemId == pocketGuide, Ct)).PlayCount);
            Assert.Equal(
                [(ImportRunTrigger.Manual, ImportRunStatus.Succeeded), (ImportRunTrigger.Manual, ImportRunStatus.Succeeded), (ImportRunTrigger.HistorySync, ImportRunStatus.Succeeded)],
                (await db.ImportRuns.AsNoTracking().Where(r => r.ImportSourceId == id).ToListAsync(Ct)).OrderBy(r => r.StartedAt).Select(r => (r.Trigger, r.Status)));
        }
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task A_self_import_through_the_encoded_type_signs_in_lists_the_configured_server_and_imports_watchlist_and_playlists(DatabaseKind kind)
    {
        await using var scene = await StartAsync(kind, postgres);
        var host = scene.Host;
        var admin = host.AdminId;
        using (var mapped = await host.SendAsync(HttpMethod.Put, $"/import/sources/{scene.SourceId}/accounts",
            new { accounts = new[] { new { sourceAccountKey = "owner", userId = (Guid?)admin } } }))
            Assert.Equal(HttpStatusCode.OK, mapped.StatusCode);
        var first = await RunAsync(host, scene.SourceId);
        Assert.Equal(1L, (long)first["report"]!["watchlist"]!["wishes"]!);

        var pin = await host.ReadAsync<JsonObject>(await host.SendAsync(HttpMethod.Post, $"{SelfRoute}/pins"));
        var pinId = (string)pin["pinId"]!;
        var pending = await host.ReadAsync<JsonObject>(await host.SendAsync(HttpMethod.Get, $"{SelfRoute}/pins/{pinId}"));
        using (var confirmed = await host.FullAsync(HttpMethod.Post, $"import/pins/{pinId}/confirm", new { account = "owner" }))
            Assert.Equal(HttpStatusCode.NoContent, confirmed.StatusCode);
        var signedIn = await host.ReadAsync<JsonObject>(await host.SendAsync(HttpMethod.Get, $"{SelfRoute}/pins/{pinId}"));
        var session = (string)signedIn["session"]!;
        var servers = await host.ReadAsync<JsonArray>(await host.SendAsync(HttpMethod.Get, $"{SelfRoute}/sessions/{session}/servers"));
        var accepted = await host.ReadAsync<JsonObject>(await host.SendAsync(HttpMethod.Post, $"{SelfRoute}/jobs",
            new { session, parts = new[] { "watchlist", "playlists" }, machineIdentifier = Server }), HttpStatusCode.Accepted);
        var jobId = accepted["jobId"]!.GetValue<Guid>();
        await host.WaitForJobAsync(jobId);
        var job = await host.ReadAsync<JsonObject>(await host.SendAsync(HttpMethod.Get, $"/self-import/jobs/{jobId}"));

        Assert.Equal(("pin-1", "CODE1", "https://example.org/fullimport/link"), (pinId, (string?)pin["code"], (string?)pin["authUrl"]));
        Assert.Equal("pending", (string?)pending["state"]);
        Assert.Equal(("signedIn", "Owner"), ((string?)signedIn["state"], (string?)signedIn["accountName"]));
        Assert.Equal([(Server, "Full server", true, true, (Guid?)scene.SourceId)],
            servers.Select(s => ((string)s!["machineIdentifier"]!, (string)s["name"]!, (bool)s["owned"]!, (bool)s["configured"]!, s["importSourceId"]?.GetValue<Guid>())));
        var result = job["result"]!.AsObject();
        Assert.Equal((0L, 0L, 1L, 0L, 1L, 2L, 0L),
            ((long)result["self.watchlist-on-shelf"]!, (long)result["self.watchlist-wishes"]!, (long)result["self.watchlist-unchanged"]!,
                (long)result["self.watchlist-private"]!, (long)result["self.playlists"]!, (long)result["self.playlist-entries"]!, (long)result["self.playlist-unmatched"]!));
        await using var db = await host.ContextAsync();
        var playlist = await db.Playlists.AsNoTracking().SingleAsync(p => p.UserId == admin, Ct);
        Assert.Equal(("Full favourites", $"{Server}:pl-1"), (playlist.Name, playlist.ImportKey));
        Assert.Equal([scene.Items["1:pocket-guide"], scene.Items["2:long-road:s01e01"]],
            await db.PlaylistEntries.AsNoTracking().Where(e => e.PlaylistId == playlist.Id).OrderBy(e => e.Position).Select(e => e.ItemId).ToListAsync(Ct));
        Assert.Equal(1, await db.WatchlistWishes.CountAsync(w => w.UserId == admin, Ct));
        Assert.Equal(1, await db.ImportRuns.CountAsync(r => r.ImportSourceId == scene.SourceId, Ct));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task An_outage_with_a_reason_answers_the_admin_text_of_the_host_and_fails_the_run_with_its_code(DatabaseKind kind)
    {
        await using var scene = await StartAsync(kind, postgres);
        var host = scene.Host;
        (string Switch, string Code, string German, string English)[] reasons =
        [
            ("fullimport-unreachable", "import.source_unreachable", "Die Quelle ist nicht erreichbar. Pr\u00fcfe die Adresse und ob der Server l\u00e4uft.",
                "The source is not reachable. Check the address and whether the server is running."),
            ("fullimport-unauthorized", "import.source_unauthorized", "Die Quelle lehnt die Zugangsdaten ab. Pr\u00fcfe das Token.",
                "The source rejects the credentials. Check the token."),
            ("fullimport-bad-response", "import.source_bad_response", "Die Quelle hat unerwartet geantwortet. Pr\u00fcfe, ob unter der Adresse der richtige Server l\u00e4uft.",
                "The source sent an unexpected answer. Check that the right server runs at this address."),
            ("fullimport-rate-limited", "import.source_rate_limited", "Die Quelle lehnt weitere Anfragen vorerst ab, auch nach einer Wartezeit. Versuch es sp\u00e4ter noch einmal.",
                "The source refuses further requests for now, even after waiting. Try again later."),
        ];

        foreach (var (name, code, german, english) in reasons)
        {
            await host.SwitchAsync(name);
            Assert.Equal((HttpStatusCode.BadRequest, code, german), await TestInAsync(host, scene.SourceId, "de"));
            Assert.Equal((HttpStatusCode.BadRequest, code, english), await TestInAsync(host, scene.SourceId, "en"));
            var accepted = await host.ReadAsync<JsonObject>(await host.SendAsync(HttpMethod.Post, "/import/runs",
                new { importSourceId = scene.SourceId, dryRun = true }), HttpStatusCode.Accepted);
            Assert.Equal(code, (await host.WaitForJobAsync(accepted["jobId"]!.GetValue<Guid>(), JobState.Failed)).Error);
            await host.SwitchAsync(name, on: false);
        }
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task A_cancelled_run_ends_while_the_source_is_silent(DatabaseKind kind)
    {
        var clock = new HourTimerClock();
        var scene = await StartAsync(kind, postgres, clock);
        var host = scene.Host;
        var stopped = false;
        try
        {
            using (var mapped = await host.SendAsync(HttpMethod.Put, $"/import/sources/{scene.SourceId}/accounts",
                new { accounts = new[] { new { sourceAccountKey = "owner", userId = (Guid?)host.AdminId } } }))
                Assert.Equal(HttpStatusCode.OK, mapped.StatusCode);
            using (var slow = await host.FullAsync(HttpMethod.Put, "state", new { modes = new Dictionary<string, string> { ["fullimport.states"] = "after:3601" } }))
                Assert.Equal(HttpStatusCode.NoContent, slow.StatusCode);
            var accepted = await host.ReadAsync<JsonObject>(await host.SendAsync(HttpMethod.Post, "/import/runs",
                new { importSourceId = scene.SourceId, dryRun = false }), HttpStatusCode.Accepted);
            await clock.Waiting.WaitAsync(ItemHost.Wait, Ct);

            stopped = true;
            await host.StopAsync().WaitAsync(ItemHost.Wait, Ct);

            await using var db = host.Db.CreateContexts().CreateDbContext();
            var job = await db.Jobs.AsNoTracking().SingleAsync(j => j.Id == accepted["jobId"]!.GetValue<Guid>(), Ct);
            Assert.Equal((JobState.Interrupted, "jobs.shutdown"), (job.State, job.Error));
            Assert.Equal(ImportRunStatus.Failed, (await db.ImportRuns.AsNoTracking().SingleAsync(r => r.JobId == job.Id, Ct)).Status);
            Assert.False(await db.AdminNotices.AnyAsync(n => n.Code == AddonErrors.HandlerFailed, Ct));
        }
        finally
        {
            if (stopped)
                host.Db.Dispose();
            else
                await scene.DisposeAsync();
        }
    }

    private static async Task<(HttpStatusCode Status, string Code, string? Detail)> TestInAsync(ItemHost host, Guid sourceId, string language)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, $"/api/v1/import/sources/{sourceId}/test");
        request.Headers.Authorization = TestAuth.Admin(host.AdminId);
        request.Headers.AcceptLanguage.ParseAdd(language);
        using var response = await host.Client.SendAsync(request, Ct);
        var problem = JsonNode.Parse(await response.Content.ReadAsStringAsync(Ct))!;
        return (response.StatusCode, (string)problem["code"]!, (string?)problem["detail"]);
    }

    /// <summary>The system clock; <see cref="Waiting"/> completes once code waits 3601 seconds on it, the silent member of the fixture.</summary>
    private sealed class HourTimerClock : TimeProvider
    {
        private readonly TaskCompletionSource _waiting = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public Task Waiting => _waiting.Task;

        public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
        {
            var timer = base.CreateTimer(callback, state, dueTime, period);
            if (dueTime == TimeSpan.FromSeconds(3601))
                _waiting.TrySetResult();
            return timer;
        }
    }
}
