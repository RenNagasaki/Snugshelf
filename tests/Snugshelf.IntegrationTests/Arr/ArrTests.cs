using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Snugshelf.Core.Data;
using Snugshelf.Core.Entities;
using Snugshelf.Core.Jobs;
using Snugshelf.Core.Libraries;
using Snugshelf.Core.Security;
using Snugshelf.Data;
using Snugshelf.Integrations.Arr;
using Snugshelf.Integrations.Managers;
using Snugshelf.IntegrationTests.Database;
using Snugshelf.IntegrationTests.Postgres;
using Snugshelf.LibraryTypes.Video;
using Snugshelf.Server.Http;
using Snugshelf.Server.Libraries;
using Snugshelf.Server.Startup;
using Snugshelf.Server.Tests;
using Snugshelf.Core.Items.Kinds;

namespace Snugshelf.IntegrationTests.Arr;

/// <summary>
/// *arr-Instanzen (D20, ARCHITECTURE §7 „Integrationen“), <c>IArrDateAdded</c> gegen nachgespielte Sonarr-/Radarr-Antworten und der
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
        var created = await running.CreateInstanceAsync(ArrKind.Sonarr, new ArrMapping("/tv/", "/media/tv/"));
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
        var test = await (await running.SendAsync(HttpMethod.Post, $"/integrations/arr/{created.Instance.Id}/test")).Content.ReadFromJsonAsync<ArrTestResult>(Json, Ct);
        Assert.True(test!.Success, test.Message);
        Assert.Contains("sonarr.test/base/api/v3/system/status", running.Arr.Requests);

        Assert.Equal(ArrErrors.KindInvalid, await CodeAsync(await running.SendAsync(HttpMethod.Put, $"/integrations/arr/{created.Instance.Id}",
            new { kind = ArrKind.Radarr, name = "x", baseUrl = "http://sonarr.test" })));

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
        var radarr = (await running.CreateInstanceAtAsync(ArrKind.Radarr, "radarr.test", new ArrMapping("/movies", movies))).Instance.Id;
        async Task<SnugshelfDbContext> Context() => await running.ContextAsync();

        await using (var db = await Context())
        {
            var row = await db.ExternalServices.AsNoTracking().SingleAsync(s => s.Id == radarr, Ct);
            Assert.Equal(("snugshelf.arr", "radarr", "radarr.test", "http://radarr.test", 0L), (row.AddonId, row.Kind, row.Name, row.BaseUrl, row.Version));
            var settings = ArrServiceSettings.Parse(row.Settings)!;
            Assert.Equal([new Core.Paths.PathMapping("/movies", movies)], settings.PathMappings);
            Assert.False(settings.RemoveEntryAfterDelete);
        }

        var renamed = await running.SendAsync(HttpMethod.Put, $"/integrations/arr/{radarr}",
            new { name = "Radarr HD", baseUrl = "http://radarr.test", pathMappings = new[] { new ArrMapping("/films", other) }, removeEntryAfterDelete = true });
        Assert.Equal(HttpStatusCode.OK, renamed.StatusCode);
        await using (var db = await Context())
        {
            var row = await db.ExternalServices.AsNoTracking().SingleAsync(s => s.Id == radarr, Ct);
            var settings = ArrServiceSettings.Parse(row.Settings)!;
            Assert.Equal(("Radarr HD", "radarr", 1L), (row.Name, row.Kind, row.Version));
            Assert.Equal([new Core.Paths.PathMapping("/films", other)], settings.PathMappings);
            Assert.True(settings.RemoveEntryAfterDelete);
        }

        var first = await running.ReadAsync<ArrRequestTargetView>(await running.SendAsync(HttpMethod.Post, $"/integrations/arr/{radarr}/targets",
            new { name = "Standard", isDefault = true, qualityProfileId = 6, rootFolderPath = "/movies", tags = new[] { 3 }, minimumAvailability = ArrMinimumAvailability.InCinemas }),
            HttpStatusCode.Created);
        await using (var db = await Context())
        {
            var row = await db.ExternalServiceTargets.AsNoTracking().SingleAsync(t => t.Id == first.Id, Ct);
            Assert.Equal((radarr, "movie", "standard", true, "Standard", 0L), (row.ServiceId, row.ContentKind, row.Quality, row.IsDefault, row.Name, row.Version));
            var settings = ArrTargetSettings.Parse(row.Settings)!;
            Assert.Equal((6, "/movies", ArrMinimumAvailability.InCinemas, (ArrSeriesType?)null, (bool?)null, true, false),
                (settings.QualityProfileId, settings.RootFolderPath, settings.MinimumAvailability, settings.SeriesType, settings.SeasonFolders, settings.SearchOnAdd,
                    settings.TagRequestsWithUser));
            Assert.Equal([3], settings.Tags);
        }

        // A default of the same content kind and quality on another service clears the first one; a 4K default does not.
        var radarr4K = (await running.CreateInstanceAtAsync(ArrKind.Radarr, "radarr4k.test", new ArrMapping("/movies", movies))).Instance.Id;
        var uhd = await running.ReadAsync<ArrRequestTargetView>(await running.SendAsync(HttpMethod.Post, $"/integrations/arr/{radarr4K}/targets",
            new { name = "4K", is4K = true, isDefault = true, qualityProfileId = 9, rootFolderPath = "/movies" }), HttpStatusCode.Created);
        await using (var db = await Context())
        {
            var kept = await db.ExternalServiceTargets.AsNoTracking().SingleAsync(t => t.Id == first.Id, Ct);
            Assert.Equal((true, 0L), (kept.IsDefault, kept.Version));
        }
        var second = await running.ReadAsync<ArrRequestTargetView>(await running.SendAsync(HttpMethod.Post, $"/integrations/arr/{radarr4K}/targets",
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
            Assert.Equal(("Standard old", "uhd", false, 2L, 9), (row.Name, row.Quality, row.IsDefault, row.Version, ArrTargetSettings.Parse(row.Settings)!.QualityProfileId));
        }
        Assert.Equal(HttpStatusCode.NoContent, (await running.SendAsync(HttpMethod.Delete, $"/integrations/arr/targets/{first.Id}")).StatusCode);

        // A pending action through the service refuses its deletion; nothing is removed.
        await using (var db = await Context())
        {
            db.ExternalPendingActions.Add(ArrRows.Unmonitor(radarr4K, ArrUnmonitorKind.Movie, new ArrUnmonitorIds(MovieId: 21).Write()));
            await db.SaveChangesAsync(Ct);
        }
        Assert.Equal((HttpStatusCode.Conflict, ArrErrors.UnmonitorPending),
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

        Assert.Equal(ArrErrors.KindInvalid, await CreateCode(new { name = "x", baseUrl = "http://a", apiKey = "k" }));
        Assert.Equal(ArrErrors.ApiKeyRequired, await CreateCode(new { kind = ArrKind.Sonarr, name = "x", baseUrl = "http://a" }));
        Assert.Equal(ArrErrors.NameInvalid, await CreateCode(new { kind = ArrKind.Sonarr, name = " ", baseUrl = "http://a", apiKey = "k" }));
        Assert.Equal(ArrErrors.UrlInvalid, await CreateCode(new { kind = ArrKind.Sonarr, name = "x", baseUrl = "ftp://a", apiKey = "k" }));
        Assert.Equal(ArrErrors.UrlInvalid, await CreateCode(new { kind = ArrKind.Sonarr, name = "x", baseUrl = "http://user:pw@a", apiKey = "k" }));
        Assert.Equal(ArrErrors.PathMappingInvalid, await CreateCode(new
        {
            kind = ArrKind.Sonarr, name = "x", baseUrl = "http://a", apiKey = "k", pathMappings = new[] { new ArrMapping("/tv", "relative") },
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
        var sonarr = await running.CreateInstanceAsync(ArrKind.Sonarr, new ArrMapping("/tv", tv));

        var ok = (await (await running.SendAsync(HttpMethod.Post, $"/integrations/arr/{sonarr.Instance.Id}/test")).Content.ReadFromJsonAsync<ArrTestResult>(Json, Ct))!;
        Assert.True(ok.Success);
        Assert.Equal("Sonarr", ok.AppName);
        Assert.Equal("4.0.15.2941", ok.Version);
        var root = Assert.Single(ok.RootFolders, r => r.Path == "/tv");
        Assert.Equal(tv, root.LocalPath);
        Assert.True(root.LocalExists);
        Assert.False(Assert.Single(ok.RootFolders, r => r.Path == "/anime").LocalExists);
        Assert.Equal([new ArrTestQualityProfile(4, "HD-1080p"), new ArrTestQualityProfile(8, "Ultra-HD")], ok.QualityProfiles);
        Assert.Equal([new ArrTestTag(2, "anime"), new ArrTestTag(7, "4k")], ok.Tags);
        // No shows library yet: none of the three series lies under a library folder of the kind.
        Assert.Equal(new ArrOwnershipSummary(3, 0, 3), ok.Ownership);

        // Radarr-Adresse als Sonarr eingetragen.
        await running.SendAsync(HttpMethod.Put, $"/integrations/arr/{sonarr.Instance.Id}", new { name = "Sonarr", baseUrl = "http://radarr.test" });
        var mismatch = (await (await running.SendAsync(HttpMethod.Post, $"/integrations/arr/{sonarr.Instance.Id}/test")).Content.ReadFromJsonAsync<ArrTestResult>(Json, Ct))!;
        Assert.Equal(ArrErrors.KindMismatch, mismatch.Code);

        await running.SendAsync(HttpMethod.Put, $"/integrations/arr/{sonarr.Instance.Id}", new { name = "Sonarr", baseUrl = "http://sonarr.test", apiKey = "wrong" });
        var unauthorized = (await (await running.SendAsync(HttpMethod.Post, $"/integrations/arr/{sonarr.Instance.Id}/test")).Content.ReadFromJsonAsync<ArrTestResult>(Json, Ct))!;
        Assert.Equal(ArrErrors.Unauthorized, unauthorized.Code);

        running.Arr.Down = true;
        var down = (await (await running.SendAsync(HttpMethod.Post, $"/integrations/arr/{sonarr.Instance.Id}/test")).Content.ReadFromJsonAsync<ArrTestResult>(Json, Ct))!;
        Assert.False(down.Success);
        Assert.Equal(ArrErrors.Unreachable, down.Code);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Connection_test_counts_entries_under_library_folders_and_unmapped_ones(DatabaseKind kind)
    {
        await using var running = await StartAsync(kind);
        var movies = running.Folder("movies");
        var radarr = await running.CreateInstanceAsync(ArrKind.Radarr, new ArrMapping("/movies", movies));
        await running.CreateLibraryAsync(VideoTypeNames.Movies, movies);
        // A shows library must not count for Radarr entries.
        await running.CreateLibraryAsync(VideoTypeNames.Shows, running.Folder("other"));
        running.Arr.Requests.Clear();

        var test = await running.ReadAsync<ArrTestResult>(await running.SendAsync(HttpMethod.Post, $"/integrations/arr/{radarr.Instance.Id}/test"), HttpStatusCode.OK);

        // Movies 21 and 22 lie under /movies (mapped into the library), 23 under /other has no mapping.
        Assert.True(test.Success, test.Message);
        Assert.Equal(new ArrOwnershipSummary(3, 2, 1), test.Ownership);
        Assert.Equal([new ArrTestQualityProfile(6, "HD-1080p"), new ArrTestQualityProfile(9, "Ultra-HD")], test.QualityProfiles);
        Assert.Equal([new ArrTestTag(3, "family"), new ArrTestTag(5, "4k")], test.Tags);
        Assert.Equal(1, running.Arr.Requests.Count(r => r == "radarr.test/api/v3/movie"));
    }

    [Fact]
    public async Task DateAdded_for_sonarr_asks_once_per_series_with_files_in_a_library_folder()
    {
        await using var running = await StartAsync(DatabaseKind.Sqlite);
        var tv = running.Folder("tv");
        await running.CreateInstanceAsync(ArrKind.Sonarr, new ArrMapping("/tv", tv));
        running.Arr.Requests.Clear();

        var dates = await running.Host.Services.GetRequiredService<IArrDateAdded>().GetByPathAsync(ContentKind.Series, [tv], Ct);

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
        await running.CreateInstanceAsync(ArrKind.Radarr, new ArrMapping("/movies", movies));
        running.Arr.Requests.Clear();
        var service = running.Host.Services.GetRequiredService<IArrDateAdded>();

        var dates = await service.GetByPathAsync(ContentKind.Movie, [movies], Ct);

        Assert.Equal(["radarr.test/api/v3/movie"], running.Arr.Requests);
        var (path, added) = Assert.Single(dates);
        Assert.Equal(Path.Combine(movies, "Quiet Orbit (2021)", "Quiet Orbit (2021) [Bluray-1080p].mkv"), path);
        Assert.Equal(2022, added.Year);

        running.Arr.Down = true;
        Assert.Empty(await service.GetByPathAsync(ContentKind.Movie, [movies], Ct));
        running.Arr.Down = false;
        Assert.Empty(await service.GetByPathAsync(ContentKind.Series, [movies], Ct));
    }

    [Fact]
    public async Task Webhook_rejects_missing_and_wrong_secrets_and_throttles()
    {
        await using var running = await StartAsync(DatabaseKind.Sqlite);
        var sonarr = await running.CreateInstanceAsync(ArrKind.Sonarr);
        var payload = ArrFixtures.Read("sonarr-webhook-test.json");

        var missing = await running.HookAsync(sonarr.Instance.Id, null, payload);
        Assert.Equal(HttpStatusCode.Unauthorized, missing.StatusCode);
        Assert.Equal("Basic", missing.Headers.WwwAuthenticate.Single().Scheme);
        Assert.Equal(HttpStatusCode.Unauthorized, (await running.HookAsync(sonarr.Instance.Id, "wrong", payload)).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await running.HookAsync(Guid.CreateVersion7(), sonarr.WebhookSecret, payload)).StatusCode);

        var test = await running.HookAsync(sonarr.Instance.Id, sonarr.WebhookSecret, payload);
        Assert.Equal(HttpStatusCode.OK, test.StatusCode);
        Assert.Equal(0, (await test.Content.ReadFromJsonAsync<ArrWebhookOutcome>(Json, Ct))!.Folders);

        // Nach den freien Fehlversuchen wartet die Prüfung (wie Login, CLAUDE.md T9), auch mit richtigem Secret.
        for (var i = 0; i < 5; i++)
            await running.HookAsync(sonarr.Instance.Id, "wrong", payload);
        var throttled = await running.HookAsync(sonarr.Instance.Id, sonarr.WebhookSecret, payload);
        Assert.Equal(HttpStatusCode.TooManyRequests, throttled.StatusCode);
        Assert.Equal(ProblemCodes.TooManyAttempts, await CodeAsync(throttled));

        // Ein neues Secret ersetzt das alte.
        var renewed = (await (await running.SendAsync(HttpMethod.Post, $"/integrations/arr/{sonarr.Instance.Id}/webhook-secret")).Content.ReadFromJsonAsync<ArrWebhookSecret>(Json, Ct))!;
        Assert.NotEqual(sonarr.WebhookSecret, renewed.WebhookSecret);

        // Anlegen und Neusetzen landen im Sicherheits-Audit, das Secret selbst nie.
        await using var context = await running.Host.Services.GetRequiredService<IDbContextFactory<SnugshelfDbContext>>().CreateDbContextAsync(Ct);
        var audits = await context.SecurityAudits.AsNoTracking().Where(a => a.Kind == SecurityAuditKind.ArrWebhookSecretIssued).ToListAsync(Ct);
        Assert.Equal(2, audits.Count);
        Assert.All(audits, a => Assert.Equal(running.AdminId, a.ActorId));
        Assert.All(audits, a => Assert.Contains(sonarr.Instance.Id.ToString(), a.Detail, StringComparison.Ordinal));
        Assert.All(audits, a => Assert.DoesNotContain(renewed.WebhookSecret, a.Detail, StringComparison.Ordinal));
        Assert.Single(audits, a => a.Detail.Contains("\"renewed\":true", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Webhook_has_its_own_rate_limit()
    {
        await using var running = await StartAsync(DatabaseKind.Sqlite, s => s.Configure<RateLimitOptions>(o => o.Hooks.PermitLimit = 2));
        var sonarr = await running.CreateInstanceAsync(ArrKind.Sonarr);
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
        var sonarr = await running.CreateInstanceAsync(ArrKind.Sonarr, new ArrMapping("/tv", tv));
        var library = await running.CreateLibraryAsync(VideoTypeNames.Shows, tv);
        var payload = ArrFixtures.Read("sonarr-webhook-download.json");

        for (var i = 0; i < 20; i++)
        {
            var response = await running.HookAsync(sonarr.Instance.Id, sonarr.WebhookSecret, payload);
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            Assert.Equal(1, (await response.Content.ReadFromJsonAsync<ArrWebhookOutcome>(Json, Ct))!.Folders);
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
        var radarr = await running.CreateInstanceAsync(ArrKind.Radarr);
        await running.CreateLibraryAsync(VideoTypeNames.Movies, running.Folder("movies"));
        var outside = await running.HookAsync(radarr.Instance.Id, radarr.WebhookSecret, ArrFixtures.Read("radarr-webhook-download.json"));
        var outcome = (await outside.Content.ReadFromJsonAsync<ArrWebhookOutcome>(Json, Ct))!;
        Assert.Equal((0, 1), (outcome.Folders, outcome.Ignored));
        Assert.Equal(0, running.Host.Services.GetRequiredService<ManagerScanDebouncer>().PendingCount);
    }

    [Fact]
    public async Task Client_reads_files_monitored_state_and_finds_entries_without_writing()
    {
        await using var running = await StartAsync(DatabaseKind.Sqlite);
        var movies = running.Folder("movies");
        var tv = running.Folder("tv");
        var radarr = await running.CreateInstanceAsync(ArrKind.Radarr, new ArrMapping("/movies", movies));
        var sonarr = await running.CreateInstanceAsync(ArrKind.Sonarr, new ArrMapping("/tv", tv));
        var client = running.Host.Services.GetRequiredService<IArrClient>();
        running.Arr.Requests.Clear();

        var movieFiles = await client.GetMovieFilesAsync(radarr.Instance.Id, 21, Ct);
        var file = Assert.Single(movieFiles.Value!);
        Assert.Equal((201, 21, 8123456789L), (file.Id, file.OwnerId, file.Size));
        Assert.Equal(Path.Combine(movies, "Quiet Orbit (2021)", "Quiet Orbit (2021) [Bluray-1080p].mkv"), file.LocalPath);

        var episodeFiles = (await client.GetEpisodeFilesAsync(sonarr.Instance.Id, 11, Ct)).Value!;
        Assert.Equal([101, 102], episodeFiles.Select(f => f.Id));
        Assert.All(episodeFiles, f => Assert.Equal((11, 1), (f.OwnerId, f.SeasonNumber)));

        var monitored = (await client.GetMonitoredAsync(sonarr.Instance.Id,
        [
            new ArrEntryRef(ArrEntryKind.Series, 11),
            new ArrEntryRef(ArrEntryKind.Season, 11, SeasonNumber: 1),
            new ArrEntryRef(ArrEntryKind.Episode, 11, EpisodeId: 1101),
            new ArrEntryRef(ArrEntryKind.Episode, 11, EpisodeId: 1102),
            new ArrEntryRef(ArrEntryKind.Series, 99),
        ], Ct)).Value!;
        Assert.Equal([true, true, true, false, null], monitored.Select(m => m.Monitored));
        // Je Serie ein Abruf der Serie und einer der Episoden.
        Assert.Single(running.Arr.Requests, r => r == "sonarr.test/base/api/v3/series/11");
        Assert.Single(running.Arr.Requests, r => r == "sonarr.test/base/api/v3/episode?seriesId=11");

        var movie = await client.FindAsync(radarr.Instance.Id, new Dictionary<string, string> { ["tmdb"] = "700001" }, Ct);
        Assert.Equal((ArrEntryKind.Movie, 21, true), (movie.Value!.Kind, movie.Value.Id, movie.Value.Monitored));
        var byImdb = await client.FindAsync(radarr.Instance.Id, new Dictionary<string, string> { ["imdb"] = "TT7000001" }, Ct);
        Assert.Equal(21, byImdb.Value!.Id);
        var show = await client.FindAsync(sonarr.Instance.Id, new Dictionary<string, string> { ["tvdb"] = "350003" }, Ct);
        Assert.Equal((13, false), (show.Value!.Id, show.Value.Monitored));
        var byTmdb = await client.FindAsync(sonarr.Instance.Id, new Dictionary<string, string> { ["tmdb"] = "90001" }, Ct);
        Assert.Equal(11, byTmdb.Value!.Id);
        var none = await client.FindAsync(radarr.Instance.Id, new Dictionary<string, string> { ["tmdb"] = "1" }, Ct);
        Assert.Equal((ArrCallStatus.NotFound, ArrErrors.EntryNotFound), (none.Status, none.Code));

        // Episoden mit *arr-IDs, Sonarrs episodeFileId 0 heißt „keine Datei“ (Review B-3).
        var episodes = (await client.GetEpisodesAsync(sonarr.Instance.Id, 11, Ct)).Value!;
        Assert.Equal([(1101, 1, 1, (int?)101, true), (1102, 1, 2, 102, false), (1103, 1, 3, null, true)],
            episodes.Select(e => (e.Id, e.SeasonNumber, e.EpisodeNumber, e.EpisodeFileId, e.Monitored)));
        Assert.Equal(ArrErrors.KindMismatch, (await client.GetEpisodesAsync(radarr.Instance.Id, 11, Ct)).Code);
        Assert.Equal(ArrCallStatus.NotFound, (await client.GetEpisodesAsync(sonarr.Instance.Id, 99, Ct)).Status);

        // Alle Einträge je Instanz in einem Aufruf, fehlende externe IDs als null.
        running.Arr.Requests.Clear();
        var films = (await client.ListEntriesAsync(radarr.Instance.Id, Ct)).Value!;
        Assert.Equal([(ArrEntryKind.Movie, 21, true, (int?)700001, (int?)null, "tt7000001"), (ArrEntryKind.Movie, 22, true, 700002, null, null),
            (ArrEntryKind.Movie, 23, true, 700003, null, null)],
            films.Select(e => (e.Kind, e.Id, e.Monitored, e.TmdbId, e.TvdbId, e.ImdbId)));
        var shows = (await client.ListEntriesAsync(sonarr.Instance.Id, Ct)).Value!;
        Assert.Equal([(11, true, (int?)90001, (int?)350001), (12, true, null, 350002), (13, false, null, 350003)],
            shows.Select(e => (e.Id, e.Monitored, e.TmdbId, e.TvdbId)));
        Assert.All(shows, e => Assert.Equal(ArrEntryKind.Series, e.Kind));
        Assert.Equal(["radarr.test/api/v3/movie", "sonarr.test/base/api/v3/series"], running.Arr.Requests);

        // Fehler der Instanz als Status, nie als Wurf; falsche Art und unbekannte Instanz ohne Anfrage.
        Assert.Equal(ArrErrors.KindMismatch, (await client.GetMovieFilesAsync(sonarr.Instance.Id, 21, Ct)).Code);
        Assert.Equal(ArrCallStatus.NotFound, (await client.GetMovieFilesAsync(Guid.CreateVersion7(), 21, Ct)).Status);
        running.Arr.Down = true;
        Assert.Equal(ArrCallStatus.Unreachable, (await client.GetEpisodeFilesAsync(sonarr.Instance.Id, 11, Ct)).Status);

        // Lesend bleibt lesend: keine einzige schreibende Anfrage.
        Assert.All(running.Arr.Methods, m => Assert.Equal(HttpMethod.Get, m));
    }
}
