using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Snugshelf.Addons.Abstractions;
using Snugshelf.Addons.Abstractions.Building;
using Snugshelf.Addons.Abstractions.Managers;
using Snugshelf.Addons.Abstractions.Requests;
using Snugshelf.Addons.Abstractions.Services;
using Snugshelf.Core.Data;
using Snugshelf.Core.Entities;
using Snugshelf.Core.Jobs;
using Snugshelf.Core.Libraries;
using Snugshelf.Core.Requests;
using Snugshelf.Integrations.Managers;
using Snugshelf.IntegrationTests.Database;
using Snugshelf.IntegrationTests.Metadata;
using Snugshelf.IntegrationTests.Postgres;
using Snugshelf.LibraryTypes.Video;
using Snugshelf.Server.Addons;
using Snugshelf.Server.Addons.Registries;
using Snugshelf.Server.Api;
using Snugshelf.Server.Http;

namespace Snugshelf.IntegrationTests.Addons;

/// <summary>
/// The addon service webhook <c>POST /hooks/addon/{serviceId}</c> and the service events (decision 9 of plan
/// <c>m8-ext-requests-managers</c>). Addons are <see cref="WebhookCaseAddon"/> installed in the test: addon A registers
/// <c>shop</c> as request backend and media manager and <c>feed</c> as request backend only, addon B <c>shop</c> as both,
/// all for movies. The handlers record what they got in their addon folder and turn a JSON body into events.
/// </summary>
public sealed class AddonWebhookTests(PostgresFixture postgres)
{
    private const string A = "org.example.hook-a";
    private const string B = "org.example.hook-b";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private sealed class RecordingSync : IRequestSync, IHoldingsSync
    {
        private int _count;

        public int Count => Volatile.Read(ref _count);

        public void Trigger() => Interlocked.Increment(ref _count);
    }

    private sealed record Running(ItemHost Host, RecordingSync Requests, RecordingSync Holdings) : IAsyncDisposable
    {
        public ValueTask DisposeAsync() => Host.DisposeAsync();
    }

    private static async Task InstallAsync(TestDatabase db, string addonId, RegistryCaseSpec spec)
    {
        var folder = AddonFixtures.Folder(db, Fixture(addonId));
        Directory.CreateDirectory(Path.Combine(folder, "translations"));
        File.Copy(typeof(AddonWebhookTests).Assembly.Location, Path.Combine(folder, "Snugshelf.IntegrationTests.dll"));
        var labels = new JsonObject();
        foreach (var kind in spec.Backends ?? [])
            labels["requestBackends." + kind] = kind;
        foreach (var kind in spec.Managers ?? [])
            labels["mediaManagers." + kind] = kind;
        await File.WriteAllTextAsync(Path.Combine(folder, "translations", "en.json"), labels.ToJsonString(), Ct);
        await File.WriteAllTextAsync(Path.Combine(folder, RegistryCaseSpec.FileName), JsonSerializer.Serialize(spec, RegistryCaseSpec.Json), Ct);
        await File.WriteAllTextAsync(Path.Combine(folder, "addon.json"), new JsonObject
        {
            ["id"] = addonId,
            ["version"] = "1.0.0",
            ["contract"] = ">=1.5 <2",
            ["entry"] = new JsonObject { ["assembly"] = "Snugshelf.IntegrationTests.dll", ["type"] = typeof(WebhookCaseAddon).FullName },
            ["license"] = "MIT",
            ["names"] = new JsonObject { ["en"] = "Webhook case" },
            ["contributes"] = new JsonObject
            {
                ["requestBackends"] = new JsonArray([.. (spec.Backends ?? []).Select(k => (JsonNode)k)]),
                ["mediaManagers"] = new JsonArray([.. (spec.Managers ?? []).Select(k => (JsonNode)k)]),
            },
        }.ToJsonString(), Ct);
        await AddonFixtures.AddStateAsync(db, addonId, "1.0.0");
    }

    private static AddonFixture Fixture(string addonId) => new(AppContext.BaseDirectory, addonId, "1.0.0");

    private static string FolderOf(ItemHost host, string addonId) => AddonFixtures.Folder(host.Db, Fixture(addonId));

    private async Task<Running> StartAsync(DatabaseKind kind)
    {
        var db = await TestDatabase.CreateAsync(kind, postgres, Ct);
        await InstallAsync(db, A, new RegistryCaseSpec(["shop", "feed"], ["shop"]));
        await InstallAsync(db, B, new RegistryCaseSpec(["shop"], ["shop"]));
        var requests = new RecordingSync();
        var holdings = new RecordingSync();
        var host = await AddonFixtures.StartAsync(db, s =>
        {
            s.AddSingleton<IRequestSync>(requests);
            s.AddSingleton<IHoldingsSync>(holdings);
            // Nothing is queued on its own; the test flushes.
            s.Configure<ManagerScanOptions>(o => (o.Debounce, o.MaxDelay) = (TimeSpan.FromDays(1), TimeSpan.FromDays(1)));
        });
        return new Running(host, requests, holdings);
    }

    private static IAddonServices ServicesOf(ItemHost host, string addonId) =>
        host.Host.Services.GetRequiredService<AddonRegistry>().Addons.Single(a => a.Id == addonId).Services.GetRequiredService<IAddonServices>();

    private static async Task<(ServiceRecord Service, string Secret)> CreateAsync(ItemHost host, string addonId, string kind, bool secret = true)
    {
        var services = ServicesOf(host, addonId);
        var service = await services.CreateAsync(new ServiceInput(kind, kind + " " + addonId, "http://shop.example.org", "{}", null), Ct);
        return (service, secret ? await services.IssueWebhookSecretAsync(service.Id, Ct) : string.Empty);
    }

    private static Task<HttpResponseMessage> HookAsync(ItemHost host, Guid serviceId, string? secret, byte[] body, string contentType = "application/json")
    {
        var content = new ByteArrayContent(body);
        content.Headers.ContentType = MediaTypeHeaderValue.Parse(contentType);
        var request = new HttpRequestMessage(HttpMethod.Post, $"/api/v1/hooks/addon/{serviceId}") { Content = content };
        if (secret is not null)
            request.Headers.Authorization = new AuthenticationHeaderValue("Basic", Convert.ToBase64String(Encoding.UTF8.GetBytes("any:" + secret)));
        return host.Client.SendAsync(request, Ct);
    }

    private static Task<HttpResponseMessage> HookAsync(ItemHost host, Guid serviceId, string? secret, object command) =>
        HookAsync(host, serviceId, secret, JsonSerializer.SerializeToUtf8Bytes(command, RegistryCaseSpec.Json));

    /// <summary>Status, the problem body without its trace id, and the challenge header.</summary>
    private static async Task<(HttpStatusCode Status, string Body, string? Challenge)> RefusalAsync(HttpResponseMessage response)
    {
        var body = JsonNode.Parse(await response.Content.ReadAsStringAsync(Ct))!.AsObject();
        body.Remove("traceId");
        return (response.StatusCode, body.ToJsonString(), response.Headers.WwwAuthenticate.SingleOrDefault()?.Scheme);
    }

    private static async Task<string> LibraryFolderAsync(ItemHost host, Guid libraryId)
    {
        await using var db = await host.ContextAsync();
        return await db.LibraryFolders.AsNoTracking().Where(f => f.LibraryId == libraryId).Select(f => f.Path).SingleAsync(Ct);
    }

    private static async Task<List<(Guid? Library, IReadOnlyList<string> Folders)>> FlushAsync(ItemHost host)
    {
        await host.Host.Services.GetRequiredService<ManagerScanDebouncer>().FlushAsync(all: true, Ct);
        await using var db = await host.ContextAsync();
        var jobs = await db.Jobs.AsNoTracking().Where(j => j.Kind == JobKinds.Scan).ToListAsync(Ct);
        return [.. jobs.Select(j => (j.TargetId, (IReadOnlyList<string>)JsonSerializer.Deserialize<ScanJobParameters>(j.Parameters!, JobJson.Options)!.Folders!))];
    }

    private static async Task<List<AdminNotice>> WaitForNoticesAsync(ItemHost host, string code)
    {
        var deadline = DateTime.UtcNow + ItemHost.Wait;
        while (true)
        {
            var notices = await host.NoticesAsync(code);
            if (notices.Count > 0 || DateTime.UtcNow > deadline)
                return notices;
            await Task.Delay(20, Ct);
        }
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task A_verified_call_hands_the_raw_body_and_content_type_to_the_manager_then_the_backend(DatabaseKind kind)
    {
        await using var running = await StartAsync(kind);
        var host = running.Host;
        var (shop, secret) = await CreateAsync(host, A, "shop");
        var (feed, feedSecret) = await CreateAsync(host, A, "feed");
        byte[] body = [0x00, 0xFF, 0x7B, 0x0A, 0x42];

        var response = await HookAsync(host, shop.Id, secret, body, "application/x-test; charset=binary");
        var feedResponse = await HookAsync(host, feed.Id, feedSecret, [0x01], "application/octet-stream");

        Assert.Equal((HttpStatusCode.NoContent, HttpStatusCode.NoContent), (response.StatusCode, feedResponse.StatusCode));
        var folder = FolderOf(host, A);
        Assert.Equal(body, await File.ReadAllBytesAsync(Path.Combine(folder, $"manager-{shop.Id}.bin"), Ct));
        Assert.Equal(body, await File.ReadAllBytesAsync(Path.Combine(folder, $"backend-{shop.Id}.bin"), Ct));
        Assert.Equal("application/x-test; charset=binary", await File.ReadAllTextAsync(Path.Combine(folder, $"manager-{shop.Id}.type"), Ct));
        Assert.Equal([0x01], await File.ReadAllBytesAsync(Path.Combine(folder, $"backend-{feed.Id}.bin"), Ct));
        Assert.Equal([$"manager {shop.Id}", $"backend {shop.Id}", $"backend {feed.Id}"], await File.ReadAllLinesAsync(Path.Combine(folder, "calls.log"), Ct));
        Assert.Equal((0, 0), (running.Requests.Count, running.Holdings.Count));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Unknown_service_missing_secret_unavailable_addon_and_wrong_secret_answer_the_same_401(DatabaseKind kind)
    {
        await using var running = await StartAsync(kind);
        var host = running.Host;
        var (shop, secret) = await CreateAsync(host, A, "shop");
        var (bare, _) = await CreateAsync(host, A, "feed", secret: false);
        var (other, otherSecret) = await CreateAsync(host, B, "shop");
        await using (var db = await host.ContextAsync())
        {
            var state = await db.AddonStates.SingleAsync(s => s.AddonId == B, Ct);
            state.Enabled = false;
            await db.SaveChangesAsync(Ct);
        }

        // Four failures in a row throttle the caller; a verified call in between resets the count.
        var refusals = new List<(HttpStatusCode, string, string?)>
        {
            await RefusalAsync(await HookAsync(host, Guid.CreateVersion7(), secret, new { })),
            await RefusalAsync(await HookAsync(host, bare.Id, secret, new { })),
            await RefusalAsync(await HookAsync(host, bare.Id, string.Empty, new { })),
        };
        Assert.Equal(HttpStatusCode.NoContent, (await HookAsync(host, shop.Id, secret, new { })).StatusCode);
        refusals.Add(await RefusalAsync(await HookAsync(host, other.Id, otherSecret, new { })));
        refusals.Add(await RefusalAsync(await HookAsync(host, shop.Id, "wrong", new { })));
        refusals.Add(await RefusalAsync(await HookAsync(host, shop.Id, null, new { })));

        var first = refusals[0];
        Assert.Equal((HttpStatusCode.Unauthorized, "Basic"), (first.Item1, first.Item3));
        Assert.Equal(AddonWebhookEndpoints.WebhookUnauthorizedCode, JsonNode.Parse(first.Item2)!["code"]!.GetValue<string>());
        Assert.All(refusals, r => Assert.Equal(first, r));
        Assert.False(File.Exists(Path.Combine(FolderOf(host, B), "calls.log")));
        Assert.Equal([$"manager {shop.Id}", $"backend {shop.Id}"], await File.ReadAllLinesAsync(Path.Combine(FolderOf(host, A), "calls.log"), Ct));
    }

    [Fact]
    public async Task A_throttled_caller_gets_429_even_with_the_right_secret()
    {
        await using var running = await StartAsync(DatabaseKind.Sqlite);
        var host = running.Host;
        var (shop, secret) = await CreateAsync(host, A, "shop");
        Assert.Equal(HttpStatusCode.NoContent, (await HookAsync(host, shop.Id, secret, new { })).StatusCode);

        for (var i = 0; i < 4; i++)
            Assert.Equal(HttpStatusCode.Unauthorized, (await HookAsync(host, shop.Id, "wrong", new { })).StatusCode);
        var throttled = await HookAsync(host, shop.Id, secret, new { });

        Assert.Equal(HttpStatusCode.TooManyRequests, throttled.StatusCode);
        Assert.Equal(ProblemCodes.TooManyAttempts, await ItemHost.CodeAsync(throttled));
        Assert.Equal([$"manager {shop.Id}", $"backend {shop.Id}"], await File.ReadAllLinesAsync(Path.Combine(FolderOf(host, A), "calls.log"), Ct));
    }

    [Fact]
    public async Task A_body_above_1_MiB_answers_413_and_reaches_no_handler_while_exactly_1_MiB_passes()
    {
        await using var running = await StartAsync(DatabaseKind.Sqlite);
        var host = running.Host;
        var (shop, secret) = await CreateAsync(host, A, "shop");

        var tooLarge = await HookAsync(host, shop.Id, secret, new byte[AddonWebhookEndpoints.MaxWebhookBytes + 1], "application/octet-stream");
        var unauthorizedFirst = await HookAsync(host, shop.Id, "wrong", new byte[AddonWebhookEndpoints.MaxWebhookBytes + 1], "application/octet-stream");

        Assert.Equal(HttpStatusCode.RequestEntityTooLarge, tooLarge.StatusCode);
        Assert.Equal(AddonWebhookEndpoints.WebhookPayloadTooLargeCode, await ItemHost.CodeAsync(tooLarge));
        Assert.Equal(HttpStatusCode.Unauthorized, unauthorizedFirst.StatusCode);
        Assert.False(File.Exists(Path.Combine(FolderOf(host, A), "calls.log")));

        var limit = await HookAsync(host, shop.Id, secret, new byte[AddonWebhookEndpoints.MaxWebhookBytes], "application/octet-stream");
        Assert.Equal(HttpStatusCode.NoContent, limit.StatusCode);
        Assert.Equal(AddonWebhookEndpoints.MaxWebhookBytes, (await File.ReadAllBytesAsync(Path.Combine(FolderOf(host, A), $"manager-{shop.Id}.bin"), Ct)).Length);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task A_throwing_handler_answers_204_and_raises_one_notice(DatabaseKind kind)
    {
        await using var running = await StartAsync(kind);
        var host = running.Host;
        var (shop, secret) = await CreateAsync(host, A, "shop");
        await File.WriteAllTextAsync(Path.Combine(FolderOf(host, A), RegistryCaseSpec.ModeFile), "throws", Ct);

        var first = await HookAsync(host, shop.Id, secret, new { });
        var second = await HookAsync(host, shop.Id, secret, new { });

        Assert.Equal((HttpStatusCode.NoContent, HttpStatusCode.NoContent), (first.StatusCode, second.StatusCode));
        Assert.Single(await WaitForNoticesAsync(host, AddonErrors.HandlerFailed));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task A_folder_change_queues_one_partial_scan_of_the_movie_library_and_ignores_folders_outside_it(DatabaseKind kind)
    {
        await using var running = await StartAsync(kind);
        var host = running.Host;
        var movies = await host.CreateLibraryAsync("Movies", VideoTypeNames.Movies, host.Folder("movies"));
        var shows = await host.CreateLibraryAsync("Shows", VideoTypeNames.Shows, host.Folder("tv"));
        var moviesFolder = await LibraryFolderAsync(host, movies.Id);
        var showsFolder = await LibraryFolderAsync(host, shows.Id);
        var (shop, secret) = await CreateAsync(host, A, "shop");

        for (var i = 0; i < 3; i++)
        {
            var response = await HookAsync(host, shop.Id, secret, new
            {
                folders = new[] { moviesFolder + "/Film (2020)", moviesFolder + "/Film (2020)/extras", showsFolder + "/Show", "/elsewhere/Film", "relative/Film", moviesFolder + "/../escape" },
            });
            Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
        }

        Assert.Equal(1, host.Host.Services.GetRequiredService<ManagerScanDebouncer>().PendingCount);
        var job = Assert.Single(await FlushAsync(host));
        Assert.Equal(movies.Id, job.Library);
        Assert.Equal([moviesFolder + "/Film (2020)"], job.Folders);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Events_for_a_service_of_another_addon_or_without_the_point_are_ignored(DatabaseKind kind)
    {
        await using var running = await StartAsync(kind);
        var host = running.Host;
        var movies = await host.CreateLibraryAsync("Movies", VideoTypeNames.Movies, host.Folder("movies"));
        var folder = await LibraryFolderAsync(host, movies.Id) + "/Film (2020)";
        var (shop, secret) = await CreateAsync(host, A, "shop");
        var (feed, _) = await CreateAsync(host, A, "feed", secret: false);
        var (other, _) = await CreateAsync(host, B, "shop", secret: false);

        await HookAsync(host, shop.Id, secret, new { service = other.Id, folders = new[] { folder }, queue = true, holdings = true });
        await HookAsync(host, shop.Id, secret, new { service = feed.Id, folders = new[] { folder } });
        await HookAsync(host, shop.Id, secret, new { service = Guid.CreateVersion7(), folders = new[] { folder }, queue = true, holdings = true });

        Assert.Equal((0, 0, 0), (host.Host.Services.GetRequiredService<ManagerScanDebouncer>().PendingCount, running.Requests.Count, running.Holdings.Count));
        Assert.Empty(await FlushAsync(host));

        await HookAsync(host, shop.Id, secret, new { service = feed.Id, queue = true });
        Assert.Equal((1, 0), (running.Requests.Count, running.Holdings.Count));
        await HookAsync(host, shop.Id, secret, new { folders = new[] { folder }, holdings = true });
        Assert.Equal((1, 1), (running.Requests.Count, running.Holdings.Count));
        var job = Assert.Single(await FlushAsync(host));
        Assert.Equal(movies.Id, job.Library);
        Assert.Equal([folder], job.Folders);
    }
}

/// <summary>What a <see cref="WebhookCaseAddon"/> handler does with a JSON body: folder changes and sync triggers, for its own service or <see cref="Service"/>.</summary>
public sealed record WebhookCaseCommand(Guid? Service, IReadOnlyList<string>? Folders, bool Queue, bool Holdings)
{
    public static WebhookCaseCommand? Of(ServiceWebhook webhook) =>
        webhook.ContentType?.StartsWith("application/json", StringComparison.Ordinal) == true && webhook.Body.Length > 0
            ? JsonSerializer.Deserialize<WebhookCaseCommand>(webhook.Body.Span, RegistryCaseSpec.Json)
            : null;
}

/// <summary>The addon folder: <c>mode.txt</c> (<c>throws</c> makes the manager's handler throw) and the records of every call.</summary>
public sealed class WebhookCaseFolder(string path)
{
    private readonly Lock _gate = new();

    public bool Throws => File.Exists(Path.Combine(path, RegistryCaseSpec.ModeFile))
        && File.ReadAllText(Path.Combine(path, RegistryCaseSpec.ModeFile)).Trim() == "throws";

    public void Record(string point, ServiceRecord service, ServiceWebhook webhook)
    {
        lock (_gate)
        {
            File.WriteAllBytes(Path.Combine(path, $"{point}-{service.Id}.bin"), webhook.Body.ToArray());
            File.WriteAllText(Path.Combine(path, $"{point}-{service.Id}.type"), webhook.ContentType ?? string.Empty);
            File.AppendAllLines(Path.Combine(path, "calls.log"), [$"{point} {service.Id}"]);
        }
    }
}

public sealed class WebhookCaseAddon : IAddon
{
    public void Configure(IAddonBuilder builder)
    {
        var spec = JsonSerializer.Deserialize<RegistryCaseSpec>(
            File.ReadAllText(Path.Combine(builder.Context.Folder, RegistryCaseSpec.FileName)), RegistryCaseSpec.Json)!;
        builder.Services.AddSingleton(new WebhookCaseFolder(builder.Context.Folder));
        var backends = spec.Backends ?? [];
        if (backends.Count > 0)
            builder.AddRequestBackend<WebhookCaseBackend<First>>(backends[0]);
        if (backends.Count > 1)
            builder.AddRequestBackend<WebhookCaseBackend<Second>>(backends[1]);
        foreach (var kind in (spec.Managers ?? []).Take(1))
            builder.AddMediaManager<WebhookCaseManager>(kind);
    }
}

public sealed class WebhookCaseBackend<TSlot>(WebhookCaseFolder folder, IRequestBackendEvents events) : IRequestBackend
{
    public IReadOnlyList<string> ContentKinds => [ServiceRules.Movie];

    public IReadOnlyList<RequestCatalogueSupport> CatalogueSupport => [new(ServiceRules.Movie, ["tmdb"], ["imdb"], [])];

    public RequestValidation ValidateTargetSettings(string settingsJson) => RequestValidation.Valid(settingsJson);

    public RequestValidation ValidateOverrides(string overridesJson) => RequestValidation.Valid(overridesJson);

    public Task<RequestSendOutcome> SendAsync(RequestSendContext context, CancellationToken cancellationToken) =>
        Task.FromResult(RequestSendOutcome.Failed("unused", typeof(TSlot).Name));

    public Task<RequestCallResult<IReadOnlyDictionary<RequestEntryQuery, RequestEntryState>>> GetEntryStatesAsync(ServiceRecord service,
        IReadOnlyList<RequestEntryQuery> entries, CancellationToken cancellationToken) =>
        Task.FromResult(RequestCallResult<IReadOnlyDictionary<RequestEntryQuery, RequestEntryState>>.Ok(new Dictionary<RequestEntryQuery, RequestEntryState>()));

    public Task<RequestCallResult<IReadOnlyList<RequestQueueEntry>>> GetQueueAsync(ServiceRecord service, IReadOnlyList<string> entryKeys,
        CancellationToken cancellationToken) =>
        Task.FromResult(RequestCallResult<IReadOnlyList<RequestQueueEntry>>.Ok([]));

    public Task<RequestCallResult<IReadOnlyList<RequestHolding>>> ListHoldingsAsync(ServiceRecord service, CancellationToken cancellationToken) =>
        Task.FromResult(RequestCallResult<IReadOnlyList<RequestHolding>>.Ok([]));

    public string? HoldingQuality(HoldingQualityInput input) => ServiceRules.Standard;

    public Task HandleWebhookAsync(ServiceRecord service, ServiceWebhook webhook, CancellationToken cancellationToken)
    {
        folder.Record("backend", service, webhook);
        if (WebhookCaseCommand.Of(webhook) is { } command)
        {
            if (command.Queue)
                events.QueueChanged(command.Service ?? service.Id);
            if (command.Holdings)
                events.HoldingsChanged(command.Service ?? service.Id);
        }
        return Task.CompletedTask;
    }
}

public sealed class WebhookCaseManager(WebhookCaseFolder folder, IMediaManagerEvents events) : IMediaManager
{
    public IReadOnlyList<string> ContentKinds => [ServiceRules.Movie];

    public IReadOnlyList<ManagerActionKind> ActionKinds => [];

    public Task<IReadOnlyList<ManagerCoverage>> GetCoverageAsync(IReadOnlyList<ServiceRecord> services, string contentKind,
        IReadOnlyList<ManagerLibrary> libraries, CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlyList<ManagerCoverage>>([.. libraries.Select(l => new ManagerCoverage(l.Id, [], true))]);

    public Task<IOwnershipSnapshot> LoadSnapshotAsync(IReadOnlyList<ServiceRecord> services, string contentKind, CancellationToken cancellationToken) =>
        Task.FromResult<IOwnershipSnapshot>(new CaseSnapshot([.. services.Select(s => s.Id)], "42"));

    public Task<ManagerCallResult<ManagerEntryFiles>> GetEntryFilesAsync(ServiceRecord service, string entryKey, ManagerScope scope,
        CancellationToken cancellationToken) =>
        Task.FromResult(ManagerCallResult<ManagerEntryFiles>.Ok(new ManagerEntryFiles([], null)));

    public Task<ManagerCallResult<bool>> DeleteFileAsync(ServiceRecord service, string entryKey, string fileKey, CancellationToken cancellationToken) =>
        Task.FromResult(ManagerCallResult<bool>.Ok(false));

    public Task<ManagerCallResult<bool>> RunActionAsync(ServiceRecord service, string actionKind, string payloadJson, CancellationToken cancellationToken) =>
        Task.FromResult(ManagerCallResult<bool>.Ok(false));

    public Task<ManagerCallResult<ManagerEntryRemoval>> RemoveEntryAfterDeleteAsync(ServiceRecord service, string entryKey,
        CancellationToken cancellationToken) =>
        Task.FromResult(ManagerCallResult<ManagerEntryRemoval>.Ok(ManagerEntryRemoval.Removed));

    public Task HandleWebhookAsync(ServiceRecord service, ServiceWebhook webhook, CancellationToken cancellationToken)
    {
        folder.Record("manager", service, webhook);
        if (folder.Throws)
            throw new InvalidOperationException("webhook broke.");
        if (WebhookCaseCommand.Of(webhook) is { Folders: { } folders } command)
            events.FoldersChanged(command.Service ?? service.Id, folders);
        return Task.CompletedTask;
    }
}
