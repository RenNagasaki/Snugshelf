using System.Net;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Snugshelf.Core.Data;
using Snugshelf.Core.Entities;
using Snugshelf.Core.Jobs;
using Snugshelf.Import;
using Snugshelf.Import.Runs;
using Snugshelf.Import.SelfImport;
using Snugshelf.Import.Watchlists;
using Snugshelf.IntegrationTests.Addons;
using Snugshelf.IntegrationTests.Database;
using Snugshelf.IntegrationTests.Metadata;
using Snugshelf.IntegrationTests.Postgres;
using Snugshelf.LibraryTypes.Video;
using Snugshelf.Server.Tests;

namespace Snugshelf.IntegrationTests.Import;

/// <summary>
/// Self-import of an addon type (decision 5 of plan <c>m8-ext-import-feeds</c>): <c>/self-import/{type}/...</c> with
/// <c>org.example.full:fullimport</c> as a URL-encoded route value, the watchlist wish keyed by the addon's catalogue
/// provider <c>bookdb</c> (decision 18), 409 <c>import.source_type_unavailable</c> for a start and a queued job once the
/// addon is disabled, 429 <c>import.source_rate_limited</c> while the source refuses; and the watchlist matching local items only through each library's identity keys. Both providers.
/// </summary>
public sealed class SelfImportAddonTypeTests(PostgresFixture postgres)
{
    private const string FullType = "org.example.full:fullimport";

    private const string Route = "/self-import/org.example.full%3Afullimport";

    private const string FullImportToken = "fullimport-token:owner";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static async Task<ItemHost> StartAsync(DatabaseKind kind, PostgresFixture postgres) =>
        await AddonFixtures.StartWithAsync(kind, postgres, AddonFixture.Full, AddonFixture.Library);

    private static async Task<string> SignInAsync(ItemHost host)
    {
        var pin = await host.ReadAsync<JsonObject>(await host.SendAsync(HttpMethod.Post, $"{Route}/pins"));
        var pinId = (string)pin["pinId"]!;
        Assert.Equal(("pin-1", "CODE1", "https://example.org/fullimport/link"), (pinId, (string?)pin["code"], (string?)pin["authUrl"]));
        var pending = await host.ReadAsync<JsonObject>(await host.SendAsync(HttpMethod.Get, $"{Route}/pins/{pinId}"));
        Assert.Equal("pending", (string?)pending["state"]);
        using (var confirmed = await host.FullAsync(HttpMethod.Post, $"import/pins/{pinId}/confirm", new { account = "owner" }))
            Assert.True(confirmed.IsSuccessStatusCode, await confirmed.Content.ReadAsStringAsync(Ct));
        var status = await host.ReadAsync<JsonObject>(await host.SendAsync(HttpMethod.Get, $"{Route}/pins/{pinId}"));
        Assert.Equal(("signedIn", "Owner"), ((string?)status["state"], (string?)status["accountName"]));
        return (string)status["session"]!;
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task An_addon_type_signs_in_lists_its_server_and_imports_the_watchlist_as_a_wish_of_its_catalogue(DatabaseKind kind)
    {
        await using var host = await StartAsync(kind, postgres);
        var user = host.AdminId;

        var session = await SignInAsync(host);
        var servers = await host.ReadAsync<List<SelfImportServerView>>(await host.SendAsync(HttpMethod.Get, $"{Route}/sessions/{session}/servers"));
        var accepted = await host.ReadAsync<JsonObject>(
            await host.SendAsync(HttpMethod.Post, $"{Route}/jobs", new { session, parts = new[] { "watchlist" } }), HttpStatusCode.Accepted);
        var jobId = Guid.Parse((string)accepted["jobId"]!);
        await host.WaitForJobAsync(jobId, JobState.Succeeded);
        var job = await host.ReadAsync<JsonObject>(await host.SendAsync(HttpMethod.Get, $"/self-import/jobs/{jobId}"));

        Assert.Equal([new SelfImportServerView("fullimport-server", "Full server", true, false, null)], servers);
        var result = job["result"]!.AsObject();
        Assert.Equal((0L, 1L, 0L, 0L, 0L),
            ((long)result["self.watchlist-on-shelf"]!, (long)result["self.watchlist-wishes"]!, (long)result["self.watchlist-unchanged"]!,
                (long)result["self.watchlist-skipped"]!, (long)result["self.watchlist-private"]!));
        await using (var db = await host.ContextAsync())
        {
            var wish = await db.WatchlistWishes.AsNoTracking().SingleAsync(w => w.UserId == user, Ct);
            Assert.Equal((DiscoverKind.Show, "bookdb", "harbour", "Harbour Tales", 1999), (wish.Kind, wish.CatalogueProvider, wish.CatalogueKey, wish.Title, wish.Year));
            var stored = await db.Jobs.AsNoTracking().SingleAsync(j => j.Id == jobId, Ct);
            Assert.Contains($"\"{FullType}\"", stored.Parameters, StringComparison.Ordinal);
            Assert.DoesNotContain(FullImportToken, stored.Parameters, StringComparison.Ordinal);
        }
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task A_type_never_registered_is_unknown(DatabaseKind kind)
    {
        await using var host = await StartAsync(kind, postgres);

        using var pin = await host.SendAsync(HttpMethod.Post, "/self-import/org.example.full%3Amissing/pins");
        using var start = await host.SendAsync(HttpMethod.Post, "/self-import/org.example.full%3Amissing/jobs", new { session = "s", parts = new[] { "watchlist" } });

        Assert.Equal((HttpStatusCode.NotFound, ImportErrors.SourceTypeUnknown), (pin.StatusCode, await ItemHost.CodeAsync(pin)));
        Assert.Equal((HttpStatusCode.NotFound, ImportErrors.SourceTypeUnknown), (start.StatusCode, await ItemHost.CodeAsync(start)));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task With_its_addon_disabled_a_start_answers_409_and_a_queued_job_fails_unavailable(DatabaseKind kind)
    {
        await using var host = await StartAsync(kind, postgres);
        var user = host.AdminId;
        var session = await SignInAsync(host);
        var sessions = host.Host.Services.GetRequiredService<SelfImportSessions>();
        var queuedToken = sessions.Move(user, FullType, sessions.AddToken(user, FullType, FullImportToken))!;

        using (var disabled = await host.SendAsync(HttpMethod.Put, $"/addons/{AddonFixture.Full.Id}/enabled", new { enabled = false }))
            Assert.Equal(HttpStatusCode.OK, disabled.StatusCode);
        using var start = await host.SendAsync(HttpMethod.Post, $"{Route}/jobs", new { session, parts = new[] { "watchlist" } });
        var parameters = new ImportRunJobParameters(DryRun: false, Watchlist: false,
            Self: new SelfImportJobParameters(user, FullType, queuedToken, [SelfImportPart.Watchlist], null));
        var queued = await host.Host.Services.GetRequiredService<IJobScheduler>()
            .EnqueueAsync(JobRequest.Create(JobKinds.ImportRun, (string?)null, (Guid?)null, parameters), Ct);
        var failed = await host.WaitForJobAsync(queued.JobId, JobState.Failed);

        Assert.Equal((HttpStatusCode.Conflict, ImportErrors.SourceTypeUnavailable), (start.StatusCode, await ItemHost.CodeAsync(start)));
        Assert.Equal(ImportErrors.SourceTypeUnavailable, failed.Error);
        Assert.Equal(FullImportToken, sessions.Peek(user, FullType, session));
        Assert.Null(sessions.Peek(user, FullType, queuedToken));
        await using var db = await host.ContextAsync();
        Assert.False(await db.WatchlistWishes.AnyAsync(Ct));
    }

    private static async Task<(HttpStatusCode Status, string Code, string? Detail)> ProblemInAsync(ItemHost host, HttpMethod method, string route, string language)
    {
        using var request = new HttpRequestMessage(method, "/api/v1" + route);
        request.Headers.Authorization = TestAuth.Admin(host.AdminId);
        request.Headers.AcceptLanguage.ParseAdd(language);
        using var response = await host.Client.SendAsync(request, Ct);
        var problem = JsonNode.Parse(await response.Content.ReadAsStringAsync(Ct))!;
        return (response.StatusCode, (string)problem["code"]!, (string?)problem["detail"]);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task A_source_that_refuses_for_too_many_requests_answers_429_and_fails_the_job_with_its_code(DatabaseKind kind)
    {
        const string RateLimited = "import.source_rate_limited";
        await using var host = await StartAsync(kind, postgres);
        var session = await SignInAsync(host);
        var pin = await host.ReadAsync<JsonObject>(await host.SendAsync(HttpMethod.Post, $"{Route}/pins"));
        (HttpMethod Method, string Route)[] calls =
        [
            (HttpMethod.Post, $"{Route}/pins"),
            (HttpMethod.Get, $"{Route}/pins/{pin["pinId"]}"),
            (HttpMethod.Get, $"{Route}/sessions/{session}/servers"),
        ];

        await host.SwitchAsync("fullimport-rate-limited");
        foreach (var (method, route) in calls)
        {
            Assert.Equal((HttpStatusCode.TooManyRequests, RateLimited, "Die Quelle lehnt weitere Anfragen vorerst ab. Versuch es in ein paar Minuten noch einmal."),
                await ProblemInAsync(host, method, route, "de"));
            Assert.Equal((HttpStatusCode.TooManyRequests, RateLimited, "The source refuses further requests for now. Try again in a few minutes."),
                await ProblemInAsync(host, method, route, "en"));
        }
        var accepted = await host.ReadAsync<JsonObject>(
            await host.SendAsync(HttpMethod.Post, $"{Route}/jobs", new { session, parts = new[] { "watchlist" } }), HttpStatusCode.Accepted);
        var jobId = Guid.Parse((string)accepted["jobId"]!);
        await host.WaitForJobAsync(jobId, JobState.Failed);
        var job = await host.ReadAsync<JsonObject>(await host.SendAsync(HttpMethod.Get, $"/self-import/jobs/{jobId}"));
        Assert.Equal(("failed", RateLimited), ((string?)job["state"], (string?)job["errorCode"]));

        await host.SwitchAsync("fullimport-unreachable");
        await host.SwitchAsync("fullimport-rate-limited", on: false);
        Assert.Equal((HttpStatusCode.BadGateway, "import.source_unreachable", "The source is not answering right now. Try again later."),
            await ProblemInAsync(host, HttpMethod.Post, $"{Route}/pins", "en"));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task The_watchlist_matches_local_titles_only_by_an_identity_key_of_their_library(DatabaseKind kind)
    {
        await using var host = await ItemHost.StartAsync(kind, postgres);
        var user = host.AdminId;
        var withTmdb = await host.CreateLibraryAsync("Shows", ItemHost.Shows, host.Folder("shows"));
        var nfoOnly = await host.CreateLibraryAsync("NFO shows", ItemHost.Shows, host.Folder("nfo"), new { metadataProviders = new[] { "nfo" } });
        var matched = await host.AddItemAsync(withTmdb.Id, VideoKinds.Show, "Leuchtturm");
        var unmatched = await host.AddItemAsync(nfoOnly.Id, VideoKinds.Show, "Fernweh");
        await using (var db = await host.ContextAsync())
        {
            db.ExternalIds.AddRange(
                new ExternalId { ItemId = matched.Id, Provider = "imdb", Value = "tt0005501" },
                new ExternalId { ItemId = unmatched.Id, Provider = "tmdb", Value = "5502" });
            await db.SaveChangesAsync(Ct);
        }
        var addedAt = new DateTimeOffset(2024, 3, 1, 12, 0, 0, TimeSpan.Zero);
        WatchlistEntry[] entries =
        [
            new(DiscoverKind.Show, "Leuchtturm", 2001, [new WatchlistExternalId("imdb", "tt0005501")], addedAt),
            new(DiscoverKind.Show, "Fernweh", 2024, [new WatchlistExternalId("tmdb", "5502")], addedAt),
        ];

        var outcome = await host.Host.Services.GetRequiredService<WatchlistApplier>().ApplyAsync(user, entries, false, Ct);

        Assert.Equal((1L, 1L, 0L, 0), (outcome.OnShelf, outcome.Wishes, outcome.Unchanged, outcome.Skipped.Count));
        await using var check = await host.ContextAsync();
        var states = await check.UserItemStates.AsNoTracking().Where(s => s.UserId == user).Select(s => new { s.ItemId, s.WatchlistAddedAt }).ToListAsync(Ct);
        Assert.Equal([(matched.Id, (DateTimeOffset?)addedAt)], states.Select(s => (s.ItemId, s.WatchlistAddedAt)));
        var wish = await check.WatchlistWishes.AsNoTracking().SingleAsync(w => w.UserId == user, Ct);
        Assert.Equal(("tmdb", "5502", "Fernweh"), (wish.CatalogueProvider, wish.CatalogueKey, wish.Title));
    }
}
