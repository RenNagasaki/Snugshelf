using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Snugshelf.Addons.Abstractions.Managers;
using Snugshelf.Core.Data;
using Snugshelf.Core.Jobs;
using Snugshelf.Core.Libraries;
using Snugshelf.Data;
using Snugshelf.Integrations.Managers;
using Snugshelf.IntegrationTests.Database;
using Snugshelf.IntegrationTests.Postgres;
using Snugshelf.LibraryTypes.Video;
using Snugshelf.Server.Http;

namespace Snugshelf.IntegrationTests.Arr;

/// <summary>
/// *arr-Instanzen (D20, ARCHITECTURE §7 „Integrationen“), the added dates of the media manager gegen nachgespielte Sonarr-/Radarr-Antworten und der
/// Webhook (§5): Secret, Drosselung, Rate-Limit <c>hooks</c>, Pfade außerhalb, Entprellung zu einem Teil-Scan-Job.
/// </summary>
public sealed class ArrTests(PostgresFixture postgres)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static readonly JsonSerializerOptions Json = ArrTestHost.Json;

    private Task<ArrTestHost> StartAsync(DatabaseKind kind, Action<IServiceCollection>? configure = null) =>
        ArrTestHost.StartAsync(kind, postgres, configure);

    private static async Task<string> CodeAsync(HttpResponseMessage response) =>
        JsonDocument.Parse(await response.Content.ReadAsStringAsync(Ct)).RootElement.GetProperty("code").GetString()!;

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Instances_are_created_changed_and_deleted_without_leaking_secrets(DatabaseKind kind)
    {
        await using var running = await StartAsync(kind);
        var created = await running.CreateInstanceAsync(ArrApp.Sonarr, new ArrMapping("/tv/", "/media/tv/"));
        Assert.True(created.WebhookSecret.Length >= 43);
        Assert.Equal("http://sonarr.test/base", created.Instance.BaseUrl);
        Assert.Equal([new Core.Paths.PathMapping("/tv", "/media/tv")], created.Instance.PathMappings);
        Assert.True(created.Instance.HasWebhookSecret);

        var raw = await (await running.SendAsync(HttpMethod.Get, "/integrations/arr")).Content.ReadAsStringAsync(Ct);
        Assert.DoesNotContain(FakeArrHandler.ApiKey, raw, StringComparison.Ordinal);
        Assert.DoesNotContain(created.WebhookSecret, raw, StringComparison.Ordinal);
        await using (var context = await running.Host.Services.GetRequiredService<IDbContextFactory<SnugshelfDbContext>>().CreateDbContextAsync(Ct))
        {
            var row = await context.ExternalServices.AsNoTracking().SingleAsync(Ct);
            Assert.DoesNotContain(FakeArrHandler.ApiKey, row.SecretEncrypted, StringComparison.Ordinal);
            Assert.NotEqual(created.WebhookSecret, row.WebhookSecretHash);
        }

        // Ändern ohne apiKey behält den Key: Der Verbindungstest klappt danach noch.
        var update = await running.SendAsync(HttpMethod.Put, $"/integrations/arr/{created.Instance.Id}",
            new { name = "Sonarr HD", baseUrl = "http://sonarr.test/base/", pathMappings = Array.Empty<object>() });
        Assert.Equal(HttpStatusCode.OK, update.StatusCode);
        var test = await (await running.SendAsync(HttpMethod.Post, $"/integrations/arr/{created.Instance.Id}/test")).Content.ReadFromJsonAsync<ArrTestData>(Json, Ct);
        Assert.True(test!.Success, test.Message);
        Assert.Contains("sonarr.test/base/api/v3/system/status", running.Arr.Requests);

        Assert.Equal(ArrCodes.KindInvalid, await CodeAsync(await running.SendAsync(HttpMethod.Put, $"/integrations/arr/{created.Instance.Id}",
            new { kind = ArrApp.Radarr, name = "x", baseUrl = "http://sonarr.test" })));

        // A shows library of the same kind no longer blocks the delete (D145): libraries do not point to instances.
        await running.CreateLibraryAsync(VideoTypeNames.Shows, running.Folder("tv"));
        Assert.Equal(HttpStatusCode.NoContent, (await running.SendAsync(HttpMethod.Delete, $"/integrations/arr/{created.Instance.Id}")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await running.SendAsync(HttpMethod.Get, $"/integrations/arr/{created.Instance.Id}")).StatusCode);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Instances_and_targets_are_stored_as_service_rows_of_the_arr_addon_with_one_default_per_content_kind_and_quality(DatabaseKind kind)
    {
        await using var running = await StartAsync(kind);
        var movies = running.Folder("movies");
        var other = running.Folder("other");
        await running.CreateLibraryAsync(VideoTypeNames.Movies, movies);
        var radarr = (await running.CreateInstanceAtAsync(ArrApp.Radarr, "radarr.test", new ArrMapping("/movies", movies))).Instance.Id;
        async Task<SnugshelfDbContext> Context() => await running.ContextAsync();

        await using (var db = await Context())
        {
            var row = await db.ExternalServices.AsNoTracking().SingleAsync(s => s.Id == radarr, Ct);
            Assert.Equal(("snugshelf.arr", "radarr", "radarr.test", "http://radarr.test", 0L), (row.AddonId, row.Kind, row.Name, row.BaseUrl, row.Version));
            Assert.Equal(ArrRows.ServiceSettings(removeEntryAfterDelete: false, new ArrMapping("/movies", movies)), row.Settings);
        }

        var renamed = await running.SendAsync(HttpMethod.Put, $"/integrations/arr/{radarr}",
            new { name = "Radarr HD", baseUrl = "http://radarr.test", pathMappings = new[] { new ArrMapping("/films", other) }, removeEntryAfterDelete = true });
        Assert.Equal(HttpStatusCode.OK, renamed.StatusCode);
        await using (var db = await Context())
        {
            var row = await db.ExternalServices.AsNoTracking().SingleAsync(s => s.Id == radarr, Ct);
            Assert.Equal(("Radarr HD", "radarr", 1L), (row.Name, row.Kind, row.Version));
            Assert.Equal(ArrRows.ServiceSettings(removeEntryAfterDelete: true, new ArrMapping("/films", other)), row.Settings);
        }

        var first = await running.ReadAsync<ArrTargetData>(await running.SendAsync(HttpMethod.Post, $"/integrations/arr/{radarr}/targets",
            new { name = "Standard", isDefault = true, qualityProfileId = 6, rootFolderPath = "/movies", tags = new[] { 3 }, minimumAvailability = ArrAvailability.InCinemas }),
            HttpStatusCode.Created);
        await using (var db = await Context())
        {
            var row = await db.ExternalServiceTargets.AsNoTracking().SingleAsync(t => t.Id == first.Id, Ct);
            Assert.Equal((radarr, "movie", "standard", true, "Standard", 0L), (row.ServiceId, row.ContentKind, row.Quality, row.IsDefault, row.Name, row.Version));
            Assert.Equal(
                """{"qualityProfileId":6,"rootFolderPath":"/movies","tags":[3],"minimumAvailability":"inCinemas","animeTags":[],"searchOnAdd":true,"tagRequestsWithUser":false}""",
                row.Settings);
        }

        // A default of the same content kind and quality on another service clears the first one; a 4K default does not.
        var radarr4K = (await running.CreateInstanceAtAsync(ArrApp.Radarr, "radarr4k.test", new ArrMapping("/movies", movies))).Instance.Id;
        var uhd = await running.ReadAsync<ArrTargetData>(await running.SendAsync(HttpMethod.Post, $"/integrations/arr/{radarr4K}/targets",
            new { name = "4K", is4K = true, isDefault = true, qualityProfileId = 9, rootFolderPath = "/movies" }), HttpStatusCode.Created);
        await using (var db = await Context())
        {
            var kept = await db.ExternalServiceTargets.AsNoTracking().SingleAsync(t => t.Id == first.Id, Ct);
            Assert.Equal((true, 0L), (kept.IsDefault, kept.Version));
        }
        var second = await running.ReadAsync<ArrTargetData>(await running.SendAsync(HttpMethod.Post, $"/integrations/arr/{radarr4K}/targets",
            new { name = "Standard too", isDefault = true, qualityProfileId = 6, rootFolderPath = "/movies" }), HttpStatusCode.Created);
        await using (var db = await Context())
        {
            var rows = await db.ExternalServiceTargets.AsNoTracking().OrderBy(t => t.Name).Select(t => new { t.Id, t.ServiceId, t.Quality, t.IsDefault, t.Version }).ToListAsync(Ct);
            Assert.Equal(
                [(uhd.Id, radarr4K, "uhd", true, 0L), (first.Id, radarr, "standard", false, 1L), (second.Id, radarr4K, "standard", true, 0L)],
                rows.Select(r => (r.Id, r.ServiceId, r.Quality, r.IsDefault, r.Version)));
        }

        var edited = await running.SendAsync(HttpMethod.Put, $"/integrations/arr/targets/{first.Id}",
            new { name = "Standard old", is4K = true, qualityProfileId = 9, rootFolderPath = "/movies", version = 1 });
        Assert.Equal(HttpStatusCode.OK, edited.StatusCode);
        await using (var db = await Context())
        {
            var row = await db.ExternalServiceTargets.AsNoTracking().SingleAsync(t => t.Id == first.Id, Ct);
            Assert.Equal(("Standard old", "uhd", false, 2L), (row.Name, row.Quality, row.IsDefault, row.Version));
            Assert.Equal(
                """{"qualityProfileId":9,"rootFolderPath":"/movies","tags":[],"minimumAvailability":"released","animeTags":[],"searchOnAdd":true,"tagRequestsWithUser":false}""",
                row.Settings);
        }
        Assert.Equal(HttpStatusCode.NoContent, (await running.SendAsync(HttpMethod.Delete, $"/integrations/arr/targets/{first.Id}")).StatusCode);

        // A pending action through the service refuses its deletion; nothing is removed.
        await using (var db = await Context())
        {
            db.ExternalPendingActions.Add(ArrRows.Unmonitor(radarr4K, ArrRows.UnmonitorMovie, """{"movieId":21}"""));
            await db.SaveChangesAsync(Ct);
        }
        Assert.Equal((HttpStatusCode.Conflict, ArrCodes.UnmonitorPending),
            await ArrTestHost.ProblemAsync(await running.SendAsync(HttpMethod.Delete, $"/integrations/arr/{radarr4K}")));
        await using (var db = await Context())
        {
            Assert.Equal(2, await db.ExternalServices.CountAsync(Ct));
            Assert.Equal(new[] { uhd.Id, second.Id }.Order(), (await db.ExternalServiceTargets.AsNoTracking().Select(t => t.Id).ToListAsync(Ct)).Order());
            await db.ExternalPendingActions.ExecuteDeleteAsync(Ct);
        }
        Assert.Equal(HttpStatusCode.NoContent, (await running.SendAsync(HttpMethod.Delete, $"/integrations/arr/{radarr4K}")).StatusCode);
        await using (var db = await Context())
        {
            Assert.Equal([radarr], await db.ExternalServices.AsNoTracking().Select(s => s.Id).ToListAsync(Ct));
            Assert.Equal(0, await db.ExternalServiceTargets.CountAsync(Ct));
        }
    }

    [Fact]
    public async Task Invalid_input_and_non_admins_are_rejected()
    {
        await using var running = await StartAsync(DatabaseKind.Sqlite);
        async Task<string> CreateCode(object body) => await CodeAsync(await running.SendAsync(HttpMethod.Post, "/integrations/arr", body));

        Assert.Equal(ArrCodes.KindInvalid, await CreateCode(new { name = "x", baseUrl = "http://a", apiKey = "k" }));
        Assert.Equal(ArrCodes.ApiKeyRequired, await CreateCode(new { kind = ArrApp.Sonarr, name = "x", baseUrl = "http://a" }));
        Assert.Equal(ArrCodes.NameInvalid, await CreateCode(new { kind = ArrApp.Sonarr, name = " ", baseUrl = "http://a", apiKey = "k" }));
        Assert.Equal(ArrCodes.UrlInvalid, await CreateCode(new { kind = ArrApp.Sonarr, name = "x", baseUrl = "ftp://a", apiKey = "k" }));
        Assert.Equal(ArrCodes.UrlInvalid, await CreateCode(new { kind = ArrApp.Sonarr, name = "x", baseUrl = "http://user:pw@a", apiKey = "k" }));
        Assert.Equal(ArrCodes.PathMappingInvalid, await CreateCode(new
        {
            kind = ArrApp.Sonarr, name = "x", baseUrl = "http://a", apiKey = "k", pathMappings = new[] { new ArrMapping("/tv", "relative") },
        }));

        var user = Guid.CreateVersion7();
        Assert.Equal(HttpStatusCode.Forbidden, (await running.SendAsync(HttpMethod.Get, "/integrations/arr", userId: user)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await running.SendAsync(HttpMethod.Post, $"/integrations/arr/{Guid.CreateVersion7()}/test")).StatusCode);
    }

    [Fact]
    public async Task Connection_test_reports_version_root_folders_and_problems()
    {
        await using var running = await StartAsync(DatabaseKind.Sqlite);
        var tv = running.Folder("tv");
        var sonarr = await running.CreateInstanceAsync(ArrApp.Sonarr, new ArrMapping("/tv", tv));

        var ok = (await (await running.SendAsync(HttpMethod.Post, $"/integrations/arr/{sonarr.Instance.Id}/test")).Content.ReadFromJsonAsync<ArrTestData>(Json, Ct))!;
        Assert.True(ok.Success);
        Assert.Equal("Sonarr", ok.AppName);
        Assert.Equal("4.0.15.2941", ok.Version);
        var root = Assert.Single(ok.RootFolders, r => r.Path == "/tv");
        Assert.Equal(tv, root.LocalPath);
        Assert.True(root.LocalExists);
        Assert.False(Assert.Single(ok.RootFolders, r => r.Path == "/anime").LocalExists);
        Assert.Equal([new ArrProfileData(4, "HD-1080p"), new ArrProfileData(8, "Ultra-HD")], ok.QualityProfiles);
        Assert.Equal([new ArrTagData(2, "anime"), new ArrTagData(7, "4k")], ok.Tags);
        // No shows library yet: none of the three series lies under a library folder of the kind.
        Assert.Equal(new ArrOwnershipData(3, 0, 3), ok.Ownership);

        // Radarr-Adresse als Sonarr eingetragen.
        await running.SendAsync(HttpMethod.Put, $"/integrations/arr/{sonarr.Instance.Id}", new { name = "Sonarr", baseUrl = "http://radarr.test" });
        var mismatch = (await (await running.SendAsync(HttpMethod.Post, $"/integrations/arr/{sonarr.Instance.Id}/test")).Content.ReadFromJsonAsync<ArrTestData>(Json, Ct))!;
        Assert.Equal(ArrCodes.KindMismatch, mismatch.Code);

        await running.SendAsync(HttpMethod.Put, $"/integrations/arr/{sonarr.Instance.Id}", new { name = "Sonarr", baseUrl = "http://sonarr.test", apiKey = "wrong" });
        var unauthorized = (await (await running.SendAsync(HttpMethod.Post, $"/integrations/arr/{sonarr.Instance.Id}/test")).Content.ReadFromJsonAsync<ArrTestData>(Json, Ct))!;
        Assert.Equal(ArrCodes.Unauthorized, unauthorized.Code);

        running.Arr.Down = true;
        var down = (await (await running.SendAsync(HttpMethod.Post, $"/integrations/arr/{sonarr.Instance.Id}/test")).Content.ReadFromJsonAsync<ArrTestData>(Json, Ct))!;
        Assert.False(down.Success);
        Assert.Equal(ArrCodes.Unreachable, down.Code);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Connection_test_counts_entries_under_library_folders_and_unmapped_ones(DatabaseKind kind)
    {
        await using var running = await StartAsync(kind);
        var movies = running.Folder("movies");
        var radarr = await running.CreateInstanceAsync(ArrApp.Radarr, new ArrMapping("/movies", movies));
        await running.CreateLibraryAsync(VideoTypeNames.Movies, movies);
        // A shows library must not count for Radarr entries.
        await running.CreateLibraryAsync(VideoTypeNames.Shows, running.Folder("other"));
        running.Arr.Requests.Clear();

        var test = await running.ReadAsync<ArrTestData>(await running.SendAsync(HttpMethod.Post, $"/integrations/arr/{radarr.Instance.Id}/test"), HttpStatusCode.OK);

        // Movies 21 and 22 lie under /movies (mapped into the library), 23 under /other has no mapping.
        Assert.True(test.Success, test.Message);
        Assert.Equal(new ArrOwnershipData(3, 2, 1), test.Ownership);
        Assert.Equal([new ArrProfileData(6, "HD-1080p"), new ArrProfileData(9, "Ultra-HD")], test.QualityProfiles);
        Assert.Equal([new ArrTagData(3, "family"), new ArrTagData(5, "4k")], test.Tags);
        Assert.Equal(1, running.Arr.Requests.Count(r => r == "radarr.test/api/v3/movie"));
    }

    [Fact]
    public async Task DateAdded_for_sonarr_asks_once_per_series_with_files_in_a_library_folder()
    {
        await using var running = await StartAsync(DatabaseKind.Sqlite);
        var tv = running.Folder("tv");
        await running.CreateInstanceAsync(ArrApp.Sonarr, new ArrMapping("/tv", tv));
        running.Arr.Requests.Clear();

        var dates = await running.Host.Services.ArrDatesAsync(ArrApp.Sonarr, tv);

        // Serie 12 hat keine Dateien, Serie 13 liegt unter /anime (kein Mapping, außerhalb der Bibliothek).
        Assert.Equal(["sonarr.test/base/api/v3/series", "sonarr.test/base/api/v3/episodefile?seriesId=11"], running.Arr.Requests);
        Assert.Equal(2, dates.Count);
        Assert.Equal(DateTimeOffset.Parse("2023-04-02T18:40:12Z", System.Globalization.CultureInfo.InvariantCulture),
            dates[Path.Combine(tv, "Northern Lights (2019)", "Season 01", "Northern Lights (2019) - S01E01 - Pilot [WEBDL-1080p].mkv")]);
    }

    [Fact]
    public async Task DateAdded_for_radarr_is_one_call_and_unavailable_instances_give_nothing()
    {
        await using var running = await StartAsync(DatabaseKind.Sqlite);
        var movies = running.Folder("movies");
        await running.CreateInstanceAsync(ArrApp.Radarr, new ArrMapping("/movies", movies));
        running.Arr.Requests.Clear();
        var services = running.Host.Services;

        var dates = await services.ArrDatesAsync(ArrApp.Radarr, movies);

        Assert.Equal(["radarr.test/api/v3/movie"], running.Arr.Requests);
        var (path, added) = Assert.Single(dates);
        Assert.Equal(Path.Combine(movies, "Quiet Orbit (2021)", "Quiet Orbit (2021) [Bluray-1080p].mkv"), path);
        Assert.Equal(2022, added.Year);

        running.Arr.Down = true;
        Assert.Empty(await services.ArrDatesAsync(ArrApp.Radarr, movies));
        running.Arr.Down = false;
        Assert.Empty(await services.ArrDatesAsync(ArrApp.Sonarr, movies));
    }

    [Fact]
    public async Task Webhook_rejects_missing_and_wrong_secrets_and_throttles()
    {
        await using var running = await StartAsync(DatabaseKind.Sqlite);
        var sonarr = await running.CreateInstanceAsync(ArrApp.Sonarr);
        var payload = ArrFixtures.Read("sonarr-webhook-test.json");

        var missing = await running.HookAsync(sonarr.Instance.Id, null, payload);
        Assert.Equal(HttpStatusCode.Unauthorized, missing.StatusCode);
        Assert.Equal("Basic", missing.Headers.WwwAuthenticate.Single().Scheme);
        Assert.Equal(HttpStatusCode.Unauthorized, (await running.HookAsync(sonarr.Instance.Id, "wrong", payload)).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await running.HookAsync(Guid.CreateVersion7(), sonarr.WebhookSecret, payload)).StatusCode);

        var test = await running.HookAsync(sonarr.Instance.Id, sonarr.WebhookSecret, payload);
        Assert.Equal(HttpStatusCode.OK, test.StatusCode);
        Assert.Equal(0, (await test.Content.ReadFromJsonAsync<ArrWebhookData>(Json, Ct))!.Folders);

        // Nach den freien Fehlversuchen wartet die Prüfung (wie Login, CLAUDE.md T9), auch mit richtigem Secret.
        for (var i = 0; i < 5; i++)
            await running.HookAsync(sonarr.Instance.Id, "wrong", payload);
        var throttled = await running.HookAsync(sonarr.Instance.Id, sonarr.WebhookSecret, payload);
        Assert.Equal(HttpStatusCode.TooManyRequests, throttled.StatusCode);
        Assert.Equal(ProblemCodes.TooManyAttempts, await CodeAsync(throttled));

        // Ein neues Secret ersetzt das alte.
        var renewed = (await (await running.SendAsync(HttpMethod.Post, $"/integrations/arr/{sonarr.Instance.Id}/webhook-secret")).Content.ReadFromJsonAsync<ArrSecretData>(Json, Ct))!;
        Assert.NotEqual(sonarr.WebhookSecret, renewed.WebhookSecret);

        // Anlegen und Neusetzen landen im Sicherheits-Audit, das Secret selbst nie.
        await using var context = await running.Host.Services.GetRequiredService<IDbContextFactory<SnugshelfDbContext>>().CreateDbContextAsync(Ct);
        var audits = await ArrSeam.SecretAuditsAsync(context, Ct);
        Assert.Equal([(running.AdminId, sonarr.Instance.Id, false), (running.AdminId, sonarr.Instance.Id, true)],
            audits.Select(a => (a.ActorId!.Value, a.ServiceId, a.Renewed)).OrderBy(a => a.Renewed));
        Assert.All(audits, a => Assert.DoesNotContain(renewed.WebhookSecret, a.Detail, StringComparison.Ordinal));
    }

    [Fact]
    public async Task Webhook_has_its_own_rate_limit()
    {
        await using var running = await StartAsync(DatabaseKind.Sqlite, s => s.Configure<RateLimitOptions>(o => o.Hooks.PermitLimit = 2));
        var sonarr = await running.CreateInstanceAsync(ArrApp.Sonarr);
        var payload = ArrFixtures.Read("sonarr-webhook-test.json");

        Assert.Equal(HttpStatusCode.OK, (await running.HookAsync(sonarr.Instance.Id, sonarr.WebhookSecret, payload)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await running.HookAsync(sonarr.Instance.Id, sonarr.WebhookSecret, payload)).StatusCode);
        var limited = await running.HookAsync(sonarr.Instance.Id, sonarr.WebhookSecret, payload);
        Assert.Equal(HttpStatusCode.TooManyRequests, limited.StatusCode);
        Assert.Equal(ProblemCodes.TooManyRequests, await CodeAsync(limited));
        // Die übrige API zählt getrennt.
        Assert.Equal(HttpStatusCode.OK, (await running.SendAsync(HttpMethod.Get, "/integrations/arr")).StatusCode);
    }

    [Fact]
    public async Task Twenty_webhooks_become_one_partial_scan_and_paths_outside_are_ignored()
    {
        await using var running = await StartAsync(DatabaseKind.Sqlite, s => s.Configure<ManagerScanOptions>(o =>
        {
            o.Debounce = TimeSpan.FromMilliseconds(500);
            o.PollInterval = TimeSpan.FromMilliseconds(50);
        }));
        var tv = running.Folder("tv");
        var sonarr = await running.CreateInstanceAsync(ArrApp.Sonarr, new ArrMapping("/tv", tv));
        var library = await running.CreateLibraryAsync(VideoTypeNames.Shows, tv);
        var payload = ArrFixtures.Read("sonarr-webhook-download.json");

        for (var i = 0; i < 20; i++)
        {
            var response = await running.HookAsync(sonarr.Instance.Id, sonarr.WebhookSecret, payload);
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            Assert.Equal(1, (await response.Content.ReadFromJsonAsync<ArrWebhookData>(Json, Ct))!.Folders);
        }

        var deadline = DateTime.UtcNow + TimeSpan.FromSeconds(20);
        while ((await running.ScanJobsAsync()).Count == 0 && DateTime.UtcNow < deadline)
            await Task.Delay(50, Ct);
        await Task.Delay(1000, Ct);
        var job = Assert.Single(await running.ScanJobsAsync());
        Assert.Equal(library.Id, job.TargetId);
        var parameters = JsonSerializer.Deserialize<ScanJobParameters>(job.Parameters, JobJson.Options)!;
        Assert.Equal([Path.Combine(tv, "Northern Lights (2019)", "Season 01")], parameters.Folders);
        Assert.Equal(ScanTriggers.Webhook, parameters.Trigger);

        // Radarr meldet einen Film unter /movies, keine Filmbibliothek hat dafür einen Ordner.
        var radarr = await running.CreateInstanceAsync(ArrApp.Radarr);
        await running.CreateLibraryAsync(VideoTypeNames.Movies, running.Folder("movies"));
        var outside = await running.HookAsync(radarr.Instance.Id, radarr.WebhookSecret, ArrFixtures.Read("radarr-webhook-download.json"));
        var outcome = (await outside.Content.ReadFromJsonAsync<ArrWebhookData>(Json, Ct))!;
        Assert.Equal((0, 1), (outcome.Folders, outcome.Ignored));
        Assert.Equal(0, running.Host.Services.GetRequiredService<ManagerScanDebouncer>().PendingCount);
    }

    [Fact]
    public async Task Files_and_monitored_states_of_an_entry_are_read_without_writing()
    {
        await using var running = await StartAsync(DatabaseKind.Sqlite);
        var movies = running.Folder("movies");
        var tv = running.Folder("tv");
        var services = running.Host.Services;
        var radarr = await services.ArrServiceAsync((await running.CreateInstanceAsync(ArrApp.Radarr, new ArrMapping("/movies", movies))).Instance.Id);
        var sonarr = await services.ArrServiceAsync((await running.CreateInstanceAsync(ArrApp.Sonarr, new ArrMapping("/tv", tv))).Instance.Id);

        var movie = (await services.ArrManager(ArrApp.Radarr).GetEntryFilesAsync(radarr, "21", ManagerScope.Entry, Ct)).Value!;
        var file = Assert.Single(movie.Files);
        Assert.Equal(("201", 8123456789L, Path.Combine(movies, "Quiet Orbit (2021)", "Quiet Orbit (2021) [Bluray-1080p].mkv")), (file.FileKey, file.Size, file.LocalPath));
        Assert.Equal(new ManagerPendingAction("unmonitor-movie", """{"movieId":21}"""), movie.PendingAction);

        // Sonarr reports episodeFileId 0 for "no file" (episode 1103): the season keeps its two files.
        var season = (await services.ArrManager(ArrApp.Sonarr).GetEntryFilesAsync(sonarr, "11", ManagerScope.Season(1), Ct)).Value!;
        Assert.Equal([("101", (int?)1), ("102", 1)], season.Files.Select(f => (f.FileKey, f.SeasonNumber)));
        Assert.Equal(new ManagerPendingAction("unmonitor-season", """{"seriesId":11,"seasonNumber":1,"episodeIds":[1101,1102,1103]}"""), season.PendingAction);

        var snapshot = await services.ArrSnapshotAsync(ArrApp.Sonarr);
        Assert.Equal([true, false, null], new[] { "11", "13", "99" }.Select(e => snapshot.IsMonitored(sonarr.Id, e)));
        running.Arr.Requests.Clear();
        ManagerMonitorRef[] references = [new("11", 1), new("11", 1, 1), new("11", 1, 2), new("99", 1)];
        var monitored = (await snapshot.GetMonitoredAsync(sonarr.Id, references, Ct)).Value!;
        Assert.Equal([(references[0], (bool?)true), (references[1], true), (references[2], false), (references[3], false)], monitored.Select(m => (m.Reference, m.Monitored)));
        Assert.Single(running.Arr.Requests, r => r == "sonarr.test/base/api/v3/series/11");
        Assert.Single(running.Arr.Requests, r => r == "sonarr.test/base/api/v3/episode?seriesId=11");

        running.Arr.Down = true;
        var down = await services.ArrManager(ArrApp.Sonarr).GetEntryFilesAsync(sonarr, "11", ManagerScope.Entry, Ct);
        Assert.Equal((ManagerCallStatus.Unavailable, ArrCodes.Unreachable), (down.Status, down.Code));
        Assert.All(running.Arr.Methods, m => Assert.Equal(HttpMethod.Get, m));
    }
}
