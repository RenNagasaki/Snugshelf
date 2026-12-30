using System.Net;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Snugshelf.Core.Data;
using Snugshelf.Core.Entities;
using Snugshelf.Integrations.Sync;
using Snugshelf.IntegrationTests.Arr;
using Snugshelf.IntegrationTests.Database;
using Snugshelf.IntegrationTests.Metadata;
using Snugshelf.IntegrationTests.Postgres;
using static Snugshelf.IntegrationTests.Addons.ArrUpgrade.ArrUpgradeHost;

namespace Snugshelf.IntegrationTests.Addons.ArrUpgrade;

/// <summary>
/// The old/new matrix of the work package <c>2026-12-30-m8-arr-addon</c> with the real package of <c>snugshelf.arr</c> on
/// a database of the image with the built-in Sonarr and Radarr code (<see cref="OldArrData"/>): upgrade, rollback,
/// upgrade again and "Delete data" on the missing row. Both providers.
/// </summary>
/// <remarks>
/// The previous image is this server without the package and with <see cref="PreviousArrServices"/>. It shows what becomes
/// of the rows there; that the real built-in code reads them is a manual check with the real image.
/// </remarks>
public sealed class ArrUpgradeTests(PostgresFixture postgres)
{
    private const string Missing = "Missing The image no longer ships this addon.";

    /// <summary><c>AddonFixtures.StartAsync</c> adds the acting admin of each start.</summary>
    private const string AdminOfTheStart = "User -0 +1";

    private static readonly string[] OldRequests =
        ["Fight Club Approved - -", "One Piece Sent 71 -", "The Matrix Failed - media_request.arr_unreachable"];

    /// <summary>
    /// What the built-in code of the previous image (commit c68eda24) sent for the same rows after a restart, recorded there
    /// with this seed: the duties oldest first, then the second file of Dune.
    /// </summary>
    private static readonly string[] ResumedDeletion =
    [
        "PUT sonarr4k.test/api/v3/episode/monitor",
        "GET sonarr4k.test/api/v3/series/81",
        "PUT sonarr4k.test/api/v3/series/81?moveFiles=false",
        "PUT sonarr.test/api/v3/episode/monitor",
        "GET radarr.test/api/v3/movie/51",
        "PUT radarr.test/api/v3/movie/51?moveFiles=false",
        "GET radarr.test/api/v3/movie",
        "GET radarr4k.test/api/v3/movie",
        "GET radarr4k.test/api/v3/moviefile?movieId=61",
        "GET radarr4k.test/api/v3/moviefile?movieId=61",
        "DELETE radarr4k.test/api/v3/moviefile/611",
        "GET radarr4k.test/api/v3/movie/61",
        "PUT radarr4k.test/api/v3/movie/61?moveFiles=false",
        "GET radarr4k.test/api/v3/movie/61",
        "GET radarr4k.test/api/v3/moviefile?movieId=61",
        "DELETE radarr4k.test/api/v3/movie/61?deleteFiles=false&addImportExclusion=true",
    ];

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static (string, bool, string?)[] Armed => [("Old movies", false, null), ("Unmonitored shows", false, null)];

    private static bool IsWrite(string request) => !request.StartsWith("GET ", StringComparison.Ordinal);

    // The movie lists of the Radarr instances are read in parallel, so only the order within one instance is fixed.
    private static string PerInstance(IEnumerable<string> requests) =>
        string.Join('\n', requests.OrderBy(r => r.Split(' ')[1].Split('/')[0], StringComparer.Ordinal));

    /// <summary>Everything the instances hold and no longer monitor.</summary>
    private static IReadOnlyList<string> Unmonitored(FakeArrHandler arr) =>
    [
        .. arr.Scenarios.SelectMany(host =>
            Off(host.Value.Movies, "movie", "id").Concat(Off(host.Value.Series, "series", "id")).Concat(Off(host.Value.Episodes, "episode", "id"))
                .Concat(host.Value.Series.SelectMany(s => Off(s!["seasons"]!.AsArray(), "season", "seasonNumber"))).Select(o => $"{host.Key} {o}"))
            .Order(StringComparer.Ordinal),
    ];

    private static IEnumerable<string> Off(JsonArray entries, string name, string number) =>
        entries.Where(e => !(bool)e!["monitored"]!).Select(e => $"{name} {(int)e![number]!}");

    private static async Task AssertDeletionFinishedAsync(ArrUpgradeHost h, OldArrData old)
    {
        var requests = h.TakeRequests();
        Assert.Equal(PerInstance(ResumedDeletion), PerInstance(requests));
        Assert.Equal(ResumedDeletion.Where(IsWrite), requests.Where(IsWrite));
        var unchanged = new FakeArrHandler();
        unchanged.UseSharedFolderFixtures();
        Assert.Equal(["radarr.test movie 51", "sonarr.test episode 7101", "sonarr4k.test episode 8201", "sonarr4k.test episode 8202", "sonarr4k.test season 2"],
            Unmonitored(h.Arr).Except(Unmonitored(unchanged)));
        await using var db = h.Db.CreateContexts().CreateDbContext();
        var candidate = await db.CleanupCandidates.AsNoTracking().SingleAsync(Ct);
        Assert.Equal((old.Candidate, CleanupCandidateState.Deleted, (string?)null), (candidate.Id, candidate.State, candidate.LastError));
        Assert.Equal(
            "[" + OldArrData.DeletedFileJson(old.DeletedFile, OldArrData.File1080(h.Db.Root), 6_100_000_051, "511", old.Radarr, "51") + ","
            + OldArrData.DeletedFileJson(old.RemainingFile, OldArrData.File2160(h.Db.Root), 31_000_000_061, "611", old.Radarr4K, "61") + "]",
            candidate.FilesDeleted);
        Assert.False(File.Exists(OldArrData.File2160(h.Db.Root)));
        Assert.Empty(await db.ExternalPendingActions.AsNoTracking().ToListAsync(Ct));
        Assert.Equal(Armed, await h.RulesAsync());
        Assert.Empty(await h.NoticesAsync());
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task The_upgrade_installs_and_loads_the_addon_and_changes_no_other_row(DatabaseKind kind)
    {
        var (h, _) = await CreateOldAsync(kind, postgres);
        using var __ = h;
        var before = await h.RowsAsync();

        await h.StartNewAsync(_ => Task.FromResult(0), cleanupRuns: false);

        Assert.Equal("Loaded", await h.AddonAsync());
        // Every start ends the interrupted run and its job and queues the two jobs that resume; the previous image does the same.
        Assert.Equal(["AddonState -0 +1", "CleanupRun -1 +1", "Job -1 +3", "SecurityAudit -0 +1", AdminOfTheStart], (await h.RowsAsync()).ChangesSince(before));
        Assert.Equal(Armed, await h.RulesAsync());
        Assert.Empty(await h.NoticesAsync());
        Assert.Empty(h.TakeRequests());
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task After_the_upgrade_the_interrupted_deletion_and_the_open_duties_finish_with_the_requests_of_the_built_in_code(DatabaseKind kind)
    {
        var (h, old) = await CreateOldAsync(kind, postgres);
        using var _ = h;

        await h.StartNewAsync(_ => Task.FromResult(0));

        await AssertDeletionFinishedAsync(h, old);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task After_the_upgrade_every_webhook_accepts_its_old_secret_and_no_other(DatabaseKind kind)
    {
        var (h, old) = await CreateOldAsync(kind, postgres);
        using var _ = h;
        (Guid Instance, string Secret)[] hooks = [(old.Radarr, OldArrData.WebhookSecret), (old.Radarr4K, "second"), (old.Sonarr, "third"), (old.Sonarr4K, "fourth")];

        var (accepted, foreign) = await h.StartNewAsync(async host =>
        {
            var answers = new List<(HttpStatusCode, string)>();
            foreach (var (instance, secret) in hooks)
                answers.Add(await HookAsync(host, instance, secret));
            return (answers, await HookAsync(host, old.Radarr, "second"));
        }, cleanupRuns: false);

        Assert.Equal(Enumerable.Repeat((HttpStatusCode.OK, """{"eventType":"Test","folders":0,"ignored":0}"""), 4), accepted);
        Assert.Equal((HttpStatusCode.Unauthorized, "arr.webhook_unauthorized"), foreign);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task After_the_upgrade_the_syncs_send_the_approved_request_with_its_overrides_and_keep_every_other_request_and_holding(DatabaseKind kind)
    {
        var (h, old) = await CreateOldAsync(kind, postgres);
        using var _ = h;
        var holdings = await StoredHoldingsAsync(h);

        var (requests, held) = await h.StartNewAsync(async host =>
        {
            var sent = await host.Host.Services.GetRequiredService<RequestSync>().RunAsync(Ct);
            return (sent, await host.Host.Services.GetRequiredService<HoldingsSync>().RunAsync(Ct));
        }, cleanupRuns: false);

        Assert.Equal((1, 0, 0), (requests.Resent, requests.Available, requests.Failed));
        Assert.Empty(requests.InstancesFailed);
        Assert.Equal(["Fight Club Sent 9001 -", .. OldRequests[1..]], await h.RequestsAsync());
        var created = Assert.Single(h.Arr.Log, r => r.Method == HttpMethod.Post && r.Path == "/api/v3/movie");
        var body = JsonNode.Parse(created.Body!)!;
        Assert.Equal(("radarr.test", 550, 9, "/movies-uhd", "[5]", "inCinemas"),
            (created.Host, (int)body["tmdbId"]!, (int)body["qualityProfileId"]!, (string)body["rootFolderPath"]!, body["tags"]!.ToJsonString(),
                (string)body["minimumAvailability"]!));
        Assert.Equal(new[] { old.Radarr, old.Radarr4K, old.Sonarr, old.Sonarr4K }.Order(), held.InstancesSynced.Order());
        Assert.Equal((0, 0), (held.Updated, held.Deleted));
        Assert.Subset((await StoredHoldingsAsync(h)).ToHashSet(), holdings.ToHashSet());
    }

    /// <summary>Every holding with its catalogue ids, without the time of the sync.</summary>
    private static async Task<IReadOnlyList<string>> StoredHoldingsAsync(ArrUpgradeHost h)
    {
        await using var db = h.Db.CreateContexts().CreateDbContext();
        var ids = (await db.ExternalHoldingCatalogueIds.AsNoTracking().ToListAsync(Ct)).ToLookup(i => i.HoldingId, i => $"{i.Provider}:{i.Key}");
        return
        [
            .. (await db.ExternalHoldings.AsNoTracking().ToListAsync(Ct)).Select(x =>
                $"{x.Id} {x.ServiceId} {x.ContentKind} {x.ExternalEntryKey} {x.QualityKey} {JsonSerializer.Serialize(x.HeldSeasons)} "
                + string.Join(',', ids[x.Id].Order(StringComparer.Ordinal))),
        ];
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task What_the_new_image_stores_for_an_instance_and_its_target_has_the_format_of_the_previous_image(DatabaseKind kind)
    {
        var (h, _) = await CreateOldAsync(kind, postgres);
        using var __ = h;
        var root = h.Db.Root;
        const string apiKey = FakeArrHandler.ApiKey;

        var (radarr, sonarr, decrypted) = await h.StartNewAsync(async host =>
        {
            async Task<ArrCreatedData> CreateAsync(string app, string url, string from, string to, object target)
            {
                var created = await host.ReadAsync<ArrCreatedData>(await host.SendAsync(HttpMethod.Post, "/integrations/arr", new
                {
                    kind = app, name = "New " + app, baseUrl = url, apiKey, pathMappings = new[] { new { from, to } }, removeEntryAfterDelete = true,
                }), HttpStatusCode.Created);
                await host.ReadAsync<ArrTargetData>(
                    await host.SendAsync(HttpMethod.Post, $"/integrations/arr/{created.Instance.Id}/targets", target), HttpStatusCode.Created);
                return created;
            }
            var movies = await CreateAsync("radarr", "http://radarr-new.test/", "/movies", OldArrData.MoviesFolder(root), new
            {
                name = "New", is4K = false, isDefault = false, qualityProfileId = 6, rootFolderPath = "/movies", tags = new[] { 3 },
                minimumAvailability = "inCinemas", searchOnAdd = true,
            });
            var shows = await CreateAsync("sonarr", "http://sonarr-new.test/base/", "/tv", OldArrData.TvFolder(root), new
            {
                name = "New", is4K = false, isDefault = false, qualityProfileId = 4, rootFolderPath = "/tv", tags = new[] { 7 }, seriesType = "standard",
                seasonFolders = true, animeQualityProfileId = 8, animeRootFolderPath = "/anime", animeTags = new[] { 2 }, searchOnAdd = true,
            });
            await using var context = await host.ContextAsync();
            var protector = host.Host.Services.GetRequiredService<IDataProtectionProvider>().CreateProtector("Snugshelf.Integrations.ArrInstance.ApiKey");
            var keys = await context.ExternalServices.Where(s => s.Name.StartsWith("New ")).Select(s => s.SecretEncrypted).ToListAsync(Ct);
            return (movies, shows, keys.Select(k => protector.Unprotect(k)).ToList());
        }, cleanupRuns: false);

        await using var db = h.Db.CreateContexts().CreateDbContext();
        var services = await db.ExternalServices.AsNoTracking().ToDictionaryAsync(s => s.Id, Ct);
        var targets = await db.ExternalServiceTargets.AsNoTracking().Where(t => t.Name == "New").ToDictionaryAsync(t => t.ServiceId, Ct);
        void AssertStored(ArrCreatedData created, string app, string url, string settings, string contentKind, string targetSettings)
        {
            var (service, target) = (services[created.Instance.Id], targets[created.Instance.Id]);
            Assert.Equal(("snugshelf.arr", app, url, "request-backend,media-manager", settings, OldArrData.HashOf(created.WebhookSecret)),
                (service.AddonId, service.Kind, service.BaseUrl, service.Points, service.Settings, service.WebhookSecretHash));
            Assert.Equal((contentKind, "standard", targetSettings), (target.ContentKind, target.Quality, target.Settings));
        }
        AssertStored(radarr, "radarr", "http://radarr-new.test", OldArrData.ServiceSettings("/movies", OldArrData.MoviesFolder(root), true), "movie",
            OldArrData.RadarrTargetSettings);
        AssertStored(sonarr, "sonarr", "http://sonarr-new.test/base", OldArrData.ServiceSettings("/tv", OldArrData.TvFolder(root), true), "series",
            OldArrData.SonarrTargetSettings);
        Assert.Equal([apiKey, apiKey], decrypted);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task On_the_previous_image_the_row_is_missing_everything_else_stays_and_armed_rules_stay_armed(DatabaseKind kind)
    {
        var (h, _) = await CreateOldAsync(kind, postgres);
        using var __ = h;
        await h.StartNewAsync(_ => Task.FromResult(0), cleanupRuns: false);
        var before = await h.RowsAsync();

        await h.StartPreviousAsync(_ => Task.FromResult(0));

        Assert.Equal(Missing, await h.AddonAsync());
        var after = await h.RowsAsync();
        Assert.Equal(["AddonState -1 +1", "Job -0 +2", AdminOfTheStart], after.ChangesSince(before));
        Assert.Equal((4, 4, 4, 6, 3), (after.Count("ExternalService"), after.Count("ExternalServiceTarget"), after.Count("ExternalHolding"),
            after.Count("ExternalHoldingCatalogueId"), after.Count("ExternalPendingAction")));
        Assert.Equal(Armed, await h.RulesAsync());
        Assert.Equal(OldRequests, await h.RequestsAsync());
        Assert.Empty(await h.NoticesAsync());
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task A_request_that_failed_on_the_new_image_shows_its_new_code_on_the_previous_one(DatabaseKind kind)
    {
        var (h, old) = await CreateOldAsync(kind, postgres);
        using var _ = h;
        await h.StartNewAsync(async host =>
        {
            h.Arr.Down = true;
            using var response = await host.SendAsync(HttpMethod.Post, $"/requests/{old.Failed}/retry");
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            return 0;
        }, cleanupRuns: false);

        var shown = await h.StartPreviousAsync(async host =>
            JsonNode.Parse(await (await host.SendAsync(HttpMethod.Get, $"/requests/{old.Failed}")).Content.ReadAsStringAsync(Ct))!);

        Assert.Equal(("failed", "snugshelf.arr.unreachable"), ((string)shown["status"]!, (string)shown["failureCode"]!));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task The_new_image_after_the_previous_one_reinstalls_the_addon_and_finishes_the_deletion_and_the_duties(DatabaseKind kind)
    {
        var (h, old) = await CreateOldAsync(kind, postgres);
        using var _ = h;
        await h.StartNewAsync(_ => Task.FromResult(0), cleanupRuns: false);
        var installed = await AddonFixtures.StateAsync(h.Db, "snugshelf.arr");
        await h.StartPreviousAsync(_ => Task.FromResult(0));
        var before = await h.RowsAsync();

        await h.StartNewAsync(_ => Task.FromResult(0), cleanupRuns: false);

        Assert.Equal(["AddonState -1 +1", "Job -0 +2", "SecurityAudit -0 +1", AdminOfTheStart], (await h.RowsAsync()).ChangesSince(before));
        Assert.Equal("Loaded", await h.AddonAsync());
        Assert.Equal(installed.Id, (await AddonFixtures.StateAsync(h.Db, "snugshelf.arr")).Id);

        var hook = await h.StartNewAsync(host => HookAsync(host, old.Radarr, OldArrData.WebhookSecret));

        Assert.Equal((HttpStatusCode.OK, """{"eventType":"Test","folders":0,"ignored":0}"""), hook);
        await AssertDeletionFinishedAsync(h, old);
        Assert.Equal(OldRequests, await h.RequestsAsync());
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Delete_data_of_the_missing_row_on_the_previous_image_deletes_every_instance_and_fails_the_sent_request(DatabaseKind kind)
    {
        var (h, _) = await CreateOldAsync(kind, postgres, midDeletion: false);
        using var __ = h;
        await h.StartNewAsync(_ => Task.FromResult(0), cleanupRuns: false);

        await h.StartPreviousAsync(host => DeleteDataAsync(host, JobState.Succeeded));

        Assert.Equal("no row", await h.AddonAsync());
        var after = await h.RowsAsync();
        Assert.Equal((0, 0, 0, 0, 0), (after.Count("ExternalService"), after.Count("ExternalServiceTarget"), after.Count("ExternalHolding"),
            after.Count("ExternalHoldingCatalogueId"), after.Count("ExternalPendingAction")));
        Assert.Equal(["Fight Club Approved - -", "One Piece Failed 71 addon.data_deleted", "The Matrix Failed - media_request.arr_unreachable"],
            await h.RequestsAsync());
        Assert.Equal([("Old movies", true, "cleanup.rule.arr_changed"), ("Unmonitored shows", true, "cleanup.rule.arr_changed")], await h.RulesAsync());
        Assert.False(Directory.Exists(Path.Combine(AddonFixtures.AddonsRoot(h.Db), "snugshelf.arr")));
        Assert.Empty(h.TakeRequests());
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Delete_data_of_the_missing_row_fails_and_keeps_the_instance_while_a_deletion_through_it_is_unfinished(DatabaseKind kind)
    {
        var (h, _) = await CreateOldAsync(kind, postgres);
        using var __ = h;
        await h.StartNewAsync(_ => Task.FromResult(0), cleanupRuns: false);
        await h.StartPreviousAsync(_ => Task.FromResult(0));
        var before = await h.RowsAsync();

        var job = await h.StartPreviousAsync(host => DeleteDataAsync(host, JobState.Failed));

        Assert.Equal("addon.deletion_running", job.Error);
        Assert.Equal(["Job -0 +3", AdminOfTheStart], (await h.RowsAsync()).ChangesSince(before));
        Assert.Equal(Missing, await h.AddonAsync());
        Assert.Equal(Armed, await h.RulesAsync());
    }
}
