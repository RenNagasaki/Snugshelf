using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Time.Testing;
using Snugshelf.Cleanup.Actions;
using Snugshelf.Cleanup.Runs;
using Snugshelf.Core.Cleanup;
using Snugshelf.Core.Data;
using Snugshelf.Core.Entities;
using Snugshelf.Core.Jobs;
using Snugshelf.Data;
using Snugshelf.Data.Cleanup;
using Snugshelf.Integrations.Managers;
using Snugshelf.Integrations.Sync;
using Snugshelf.IntegrationTests.Cleanup.ArrDelete;
using Snugshelf.IntegrationTests.Database;
using Snugshelf.IntegrationTests.Metadata;
using Snugshelf.IntegrationTests.Postgres;
using Snugshelf.IntegrationTests.Scanning;
using Snugshelf.LibraryTypes.Video;
using Snugshelf.Scanning.Probing;
using Snugshelf.Server.Tests;

namespace Snugshelf.IntegrationTests.Addons;

/// <summary>
/// A host with <c>Fixtures.Library</c> (catalogue <c>bookdb</c>) and <c>Fixtures.Full</c> (request backend <c>bookshop</c>,
/// media manager <c>vault</c>) installed, driven over HTTP: an injected clock at the start time, a fake TMDB that knows movie
/// 603, a fake ffprobe, no file watcher, scan and refresh jobs without effect, and the request sync, holdings sync and manager
/// scan debouncer never running on their own (tests call them). <see cref="RestartAsync"/> starts again on the same database.
/// </summary>
internal sealed class ServiceFixtureHost : IAsyncDisposable
{
    public const string FullId = "org.example.full";
    public const string Bookshop = "bookshop";
    public const string Vault = "vault";
    public const string Shelf = """{"shelf":"main"}""";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private ServiceFixtureHost(TestDatabase db, ItemHost host, TimerClock clock, Action<IServiceCollection>? extra) =>
        (Db, Host, Clock, _extra) = (db, host, clock, extra);

    private readonly Action<IServiceCollection>? _extra;

    public TestDatabase Db { get; }

    public ItemHost Host { get; private set; }

    public TimerClock Clock { get; }

    public IServiceProvider Services => Host.Host.Services;

    public static async Task<ServiceFixtureHost> StartAsync(DatabaseKind kind, PostgresFixture postgres, Action<IServiceCollection>? extra = null,
        bool advancedBookshop = false)
    {
        var db = await TestDatabase.CreateAsync(kind, postgres, Ct);
        await AddonFixtures.InstallAsync(db, AddonFixture.Library);
        await AddonFixtures.InstallAsync(db, AddonFixture.Full);
        if (advancedBookshop)
            await File.WriteAllTextAsync(Path.Combine(AddonFixtures.Folder(db, AddonFixture.Full), "bookshop-advanced"), "", Ct);
        var clock = new TimerClock(SnugshelfDbContext.TruncateToMicroseconds(DateTimeOffset.UtcNow));
        var host = await AddonFixtures.StartAsync(db, Configure(clock, extra), ("Library:FileWatcher", "false"));
        return new ServiceFixtureHost(db, host, clock, extra);
    }

    private static Action<IServiceCollection> Configure(FakeTimeProvider clock, Action<IServiceCollection>? extra) => s =>
    {
        s.AddSingleton<TimeProvider>(clock);
        FakeProviders.Use(s, new FakeWeb()
            .Json("/3/movie/603", """{"id": 603, "title": "The Matrix", "release_date": "1999-03-31", "poster_path": "/matrix.jpg", "original_language": "en", "genres": [{"id": 28}]}"""));
        s.AddSingleton<IMediaProbe>(new FakeProbe());
        s.AddSingleton<IJobHandler>(new Snugshelf.IntegrationTests.Cleanup.ArrDelete.NoJob(JobKinds.Scan));
        s.AddSingleton<IJobHandler>(new Snugshelf.IntegrationTests.Cleanup.ArrDelete.NoJob(JobKinds.MetadataRefresh));
        s.Configure<RequestSyncOptions>(o => o.PollInterval = TimeSpan.FromDays(40));
        s.Configure<ArrLibrarySyncOptions>(o => o.PollInterval = TimeSpan.FromDays(40));
        s.Configure<ManagerScanOptions>(o => (o.Debounce, o.MaxDelay) = (TimeSpan.FromDays(1), TimeSpan.FromDays(1)));
        extra?.Invoke(s);
    };

    /// <summary>Stops the host, sets the <c>Fixtures.Full</c> state row to <paramref name="fullEnabled"/> and starts again.</summary>
    public async Task RestartAsync(bool fullEnabled = true)
    {
        await Host.StopAsync();
        await using (var context = Db.CreateContexts().CreateDbContext())
        {
            var state = await context.AddonStates.SingleAsync(a => a.AddonId == FullId, Ct);
            state.Enabled = fullEnabled;
            await context.SaveChangesAsync(Ct);
        }
        Host = await AddonFixtures.StartAsync(Db, Configure(Clock, _extra), ("Library:FileWatcher", "false"));
    }

    public Task<SnugshelfDbContext> ContextAsync() => Host.ContextAsync();

    public Task<HttpResponseMessage> SendAsync(HttpMethod method, string url, object? body = null, Guid? userId = null) =>
        Host.SendAsync(method, url, body, userId);

    public Task<HttpResponseMessage> FullAsync(HttpMethod method, string path, object? body = null) => Host.FullAsync(method, path, body);

    public static async Task<JsonNode> JsonAsync(HttpResponseMessage response, HttpStatusCode expected = HttpStatusCode.OK)
    {
        var text = await response.Content.ReadAsStringAsync(Ct);
        Assert.True(response.StatusCode == expected, $"{response.StatusCode}: {text}");
        return JsonNode.Parse(text)!;
    }

    /// <summary>Status and <c>code</c> of a problem answer.</summary>
    public static async Task<(HttpStatusCode Status, string? Code)> ProblemAsync(HttpResponseMessage response)
    {
        var text = await response.Content.ReadAsStringAsync(Ct);
        return (response.StatusCode, text.Length == 0 ? null : JsonNode.Parse(text)?["code"]?.GetValue<string>());
    }

    /// <summary>A service of the Full fixture through its <c>POST services</c> endpoint; returns its id.</summary>
    public async Task<Guid> ServiceAsync(string kind, object settings, string name = "")
    {
        var created = await JsonAsync(await FullAsync(HttpMethod.Post, "services", new
        {
            kind, name = name.Length == 0 ? kind : name, baseUrl = $"http://{kind}.example.org", settings, secret = (string?)null,
        }), HttpStatusCode.Created);
        return created["id"]!.GetValue<Guid>();
    }

    /// <summary>A target of a bookshop service through <c>POST services/{id}/targets</c>; returns its id.</summary>
    public async Task<Guid> TargetAsync(Guid serviceId, string contentKind, string quality = "standard", bool isDefault = true)
    {
        var created = await JsonAsync(await FullAsync(HttpMethod.Post, $"services/{serviceId}/targets", new
        {
            contentKind, name = contentKind + " " + quality, quality, isDefault, settings = JsonNode.Parse(Shelf),
        }), HttpStatusCode.Created);
        return created["id"]!.GetValue<Guid>();
    }

    /// <summary>A bookshop service with a standard default target for movies and series.</summary>
    public async Task<Guid> BookshopAsync()
    {
        var shop = await ServiceAsync(Bookshop, new { }, "Shop");
        await TargetAsync(shop, "movie");
        await TargetAsync(shop, "series");
        return shop;
    }

    public async Task<string> WebhookSecretAsync(Guid serviceId) =>
        (await JsonAsync(await FullAsync(HttpMethod.Post, $"services/{serviceId}/webhook-secret")))["secret"]!.GetValue<string>();

    /// <summary><c>PUT state</c> of the Full fixture (entries, progress, holdings, vaultFiles, vaultRemoved, modes).</summary>
    public async Task StateAsync(object body)
    {
        var response = await FullAsync(HttpMethod.Put, "state", body);
        Assert.True(response.StatusCode == HttpStatusCode.NoContent, $"{response.StatusCode}: {await response.Content.ReadAsStringAsync(Ct)}");
    }

    /// <summary>The value of a global store row of the Full fixture, <c>null</c> when absent.</summary>
    public async Task<JsonNode?> StoreAsync(string key)
    {
        var response = await FullAsync(HttpMethod.Get, "store/global/" + Uri.EscapeDataString(key));
        if (response.StatusCode == HttpStatusCode.NotFound)
            return null;
        return (await JsonAsync(response))["value"];
    }

    public Task<IReadOnlyDictionary<string, int>> CountersAsync() => Host.CountersAsync();

    /// <summary>The failure or delay <paramref name="mode"/> of one member, replacing every mode set before.</summary>
    public Task ModeAsync(string member, string mode) => StateAsync(new { modes = new Dictionary<string, string> { [member] = mode } });

    public Task NoModesAsync() => StateAsync(new { modes = new Dictionary<string, string>() });

    /// <summary>
    /// The time limit of an asynchronous member on the host's clock: one second below it the answer of
    /// <paramref name="call"/> comes, at the limit the call ends without the addon's answer, and a cancelled caller gets its
    /// cancellation at once. The three results: the late answer, the answer at the limit, whether the cancellation passed.
    /// </summary>
    public async Task<(T Late, T AtLimit, bool Cancelled)> LimitAsync<T>(string member, int limitSeconds, Func<CancellationToken, Task<T>> call)
    {
        await ModeAsync(member, $"after:{limitSeconds - 1}");
        var late = call(Ct);
        Clock.Advance(TimeSpan.FromSeconds(limitSeconds - 1) - TimeSpan.FromMilliseconds(1));
        Assert.False(late.IsCompleted, $"{member} answered before its delay.");
        Clock.Advance(TimeSpan.FromMilliseconds(1));
        var lateAnswer = await late.WaitAsync(ItemHost.Wait, Ct);

        await ModeAsync(member, $"after:{limitSeconds + 1}");
        var over = call(Ct);
        Clock.Advance(TimeSpan.FromSeconds(limitSeconds) - TimeSpan.FromMilliseconds(1));
        Assert.False(over.IsCompleted, $"{member} ended before its limit.");
        Clock.Advance(TimeSpan.FromMilliseconds(1));
        var overAnswer = await over.WaitAsync(ItemHost.Wait, Ct);

        using var caller = new CancellationTokenSource();
        var cancelled = call(caller.Token);
        await caller.CancelAsync();
        var passed = false;
        try
        {
            await cancelled.WaitAsync(ItemHost.Wait, Ct);
        }
        catch (OperationCanceledException)
        {
            passed = true;
        }
        await NoModesAsync();
        return (lateAnswer, overAnswer, passed);
    }

    public Task SwitchAsync(string name, bool on = true) => Host.SwitchAsync(name, on);

    public async Task<Guid> UserAsync(string name)
    {
        await using var db = await ContextAsync();
        var user = new User { Name = name, NameKey = User.NormalizeName(name), Role = UserRole.User, CanRequest = true, CreatedAt = Clock.GetUtcNow() };
        db.Users.Add(user);
        await db.SaveChangesAsync(Ct);
        return user.Id;
    }

    public async Task<MediaRequest> RequestRowAsync(Guid id)
    {
        await using var db = await ContextAsync();
        return await db.MediaRequests.AsNoTracking().SingleAsync(r => r.Id == id, Ct);
    }

    public async Task<List<AdminNotice>> NoticesAsync(string code)
    {
        await using var db = await ContextAsync();
        return await db.AdminNotices.AsNoTracking().Where(n => n.Code == code).OrderBy(n => n.Scope).ToListAsync(Ct);
    }

    /// <summary>Waits (real time, bounded) until a notice of <paramref name="code"/> exists; the notice is raised after the call returns.</summary>
    public async Task<List<AdminNotice>> WaitForNoticesAsync(string code)
    {
        var deadline = DateTime.UtcNow + ItemHost.Wait;
        while (true)
        {
            var notices = await NoticesAsync(code);
            if (notices.Count > 0 || DateTime.UtcNow > deadline)
                return notices;
            await Task.Delay(20, Ct);
        }
    }

    public Task<T> AdvanceUntilAsync<T>(Task<T> call) => AdvanceUntilAsync(call, TimeSpan.FromSeconds(1));

    /// <summary>
    /// Advances the clock by <paramref name="step"/> until <paramref name="call"/> ends (a slow addon member waits on it), at
    /// most by 20 minutes: longer than every limit of an addon call.
    /// </summary>
    public async Task<T> AdvanceUntilAsync<T>(Task<T> call, TimeSpan step)
    {
        for (var waited = TimeSpan.Zero; waited < TimeSpan.FromMinutes(20) && !call.IsCompleted; waited += step)
        {
            Clock.Advance(step);
            await Task.WhenAny(call, Task.Delay(10, Ct));
        }
        return await call;
    }

    public RequestSync RequestSync => Services.GetRequiredService<RequestSync>();

    public HoldingsSync HoldingsSync => Services.GetRequiredService<HoldingsSync>();

    public async Task<string> LibraryFolderAsync(Guid libraryId)
    {
        await using var db = await ContextAsync();
        return await db.LibraryFolders.AsNoTracking().Where(f => f.LibraryId == libraryId).Select(f => f.Path).SingleAsync(Ct);
    }

    /// <summary>A movie item with one version and one file on disk (<paramref name="content"/> sets its size) below the library folder.</summary>
    public async Task<(Guid ItemId, Guid FileId, string Path)> MovieAsync(Guid libraryId, string title, string content = "media", int addedDaysAgo = 400)
    {
        await using var db = await ContextAsync();
        var folder = await db.LibraryFolders.AsNoTracking().SingleAsync(f => f.LibraryId == libraryId, Ct);
        var path = System.IO.Path.Combine(folder.Path, title, title + ".mkv");
        Directory.CreateDirectory(System.IO.Path.GetDirectoryName(path)!);
        await File.WriteAllTextAsync(path, content, Ct);
        var added = Clock.GetUtcNow().AddDays(-addedDaysAgo);
        var item = new Item
        {
            LibraryId = libraryId, Kind = VideoKinds.Movie, Title = title, SortTitle = title, AddedAt = added, AddedAtSource = AddedAtSource.Scan,
            CreatedAt = added, UpdatedAt = added,
        };
        var version = new MediaVersion { ItemId = item.Id, Width = 1920, Height = 1080 };
        var file = new MediaFile { MediaVersionId = version.Id, Path = path, Size = content.Length, MTime = added, LibraryFolderId = folder.Id };
        db.AddRange(item, version, file);
        await db.SaveChangesAsync(Ct);
        return (item.Id, file.Id, path);
    }

    /// <summary>A rule row on one library (DryRun unless <paramref name="armed"/>).</summary>
    public async Task<CleanupRule> RuleAsync(string name, CleanupAction action, CleanupConditionNode conditions, Guid library, bool armed,
        CleanupScope scope = CleanupScope.Movie)
    {
        var now = Clock.GetUtcNow();
        var rule = new CleanupRule
        {
            Name = name, NameKey = name.ToUpperInvariant(), Scope = scope, Action = action, Conditions = CleanupConditions.Write(conditions),
            DryRun = !armed, ArmedAt = armed ? now : null, GraceDays = 0, CreatedAt = now, ChangedAt = now,
        };
        await using var db = await ContextAsync();
        db.CleanupRules.Add(rule);
        db.CleanupRuleLibraries.Add(new CleanupRuleLibrary { RuleId = rule.Id, LibraryId = library });
        await db.SaveChangesAsync(Ct);
        return rule;
    }

    public async Task<CleanupRule> RuleRowAsync(Guid ruleId)
    {
        await using var db = await ContextAsync();
        return await db.CleanupRules.AsNoTracking().SingleAsync(r => r.Id == ruleId, Ct);
    }

    /// <summary>An <c>Executing</c> candidate of <paramref name="rule"/> for the item, as the run leaves it.</summary>
    public async Task<Guid> ExecutingCandidateAsync(CleanupRule rule, Guid itemId, Guid libraryId)
    {
        var now = Clock.GetUtcNow();
        var run = new CleanupRun { RuleId = rule.Id, StartedAt = now };
        var candidates = Services.GetRequiredService<ICleanupCandidates>();
        await using var db = await ContextAsync();
        db.CleanupRuns.Add(run);
        await db.SaveChangesAsync(Ct);
        var tracked = await db.CleanupRules.SingleAsync(r => r.Id == rule.Id, Ct);
        await candidates.CreateOrMergeAsync(db, tracked, [new CleanupMatch(itemId, null, libraryId, "item", 1, [], [])], now, Ct);
        await db.SaveChangesAsync(Ct);
        var id = await db.CleanupCandidates.Where(c => c.ItemId == itemId && c.State == CleanupCandidateState.Pending).Select(c => c.Id).SingleAsync(Ct);
        await candidates.BeginExecutingAsync(db, id, run.Id, now, Ct);
        await db.SaveChangesAsync(Ct);
        return id;
    }

    /// <summary>The <c>DeleteViaArr</c> action and the step loop from the stored state of the candidate, as a run does.</summary>
    public async Task<CleanupStepLoopResult> RunCandidateAsync(Guid candidateId, CleanupScope scope = CleanupScope.Movie)
    {
        CleanupExecution execution;
        await using (var db = await ContextAsync())
        {
            var c = await db.CleanupCandidates.AsNoTracking().SingleAsync(x => x.Id == candidateId, Ct);
            execution = new CleanupExecution(c.Id, c.ItemId, c.MediaVersionId, c.LibraryId, scope, c.Step, CleanupFiles.Read(c.FilesDeleted))
            {
                Cache = new CleanupRunCache(),
            };
        }
        var action = Services.GetRequiredService<CleanupActionRegistry>().For(CleanupAction.DeleteViaManager);
        var plan = await action.PrepareAsync(execution, Ct);
        return await Services.GetRequiredService<CleanupStepLoop>().ExecuteAsync(action, execution, plan, Ct);
    }

    public async Task<CleanupCandidate> CandidateRowAsync(Guid candidateId)
    {
        await using var db = await ContextAsync();
        return await db.CleanupCandidates.AsNoTracking().SingleAsync(c => c.Id == candidateId, Ct);
    }

    /// <summary><c>POST /hooks/addon/{serviceId}</c> with HTTP Basic (any user name, the secret as password) when <paramref name="secret"/> is set.</summary>
    public Task<HttpResponseMessage> HookAsync(Guid serviceId, string? secret, byte[] body, string contentType = "application/json")
    {
        var content = new ByteArrayContent(body);
        content.Headers.ContentType = MediaTypeHeaderValue.Parse(contentType);
        var request = new HttpRequestMessage(HttpMethod.Post, $"/api/v1/hooks/addon/{serviceId}") { Content = content };
        if (secret is not null)
            request.Headers.Authorization = new AuthenticationHeaderValue("Basic", Convert.ToBase64String(Encoding.UTF8.GetBytes("vault:" + secret)));
        return Host.Client.SendAsync(request, Ct);
    }

    public Task<HttpResponseMessage> HookAsync(Guid serviceId, string? secret, object body) =>
        HookAsync(serviceId, secret, JsonSerializer.SerializeToUtf8Bytes(body));

    /// <summary>Flushes the manager scan debouncer and answers every scan job with its library and folders.</summary>
    public async Task<List<(Guid? Library, IReadOnlyList<string>? Folders)>> FlushScansAsync()
    {
        await Services.GetRequiredService<ManagerScanDebouncer>().FlushAsync(all: true, Ct);
        await using var db = await ContextAsync();
        var jobs = await db.Jobs.AsNoTracking().Where(j => j.Kind == JobKinds.Scan).ToListAsync(Ct);
        return [.. jobs.Select(j => (j.TargetId, JsonSerializer.Deserialize<ScanJobParameters>(j.Parameters!, JobJson.Options)!.Folders))];
    }

    public async ValueTask DisposeAsync()
    {
        await Host.StopAsync();
        Db.Dispose();
    }
}

/// <summary>A fake clock that tells when code waits on it for a given time (a slow addon member, a time limit).</summary>
internal sealed class TimerClock(DateTimeOffset start) : FakeTimeProvider(start)
{
    private readonly System.Collections.Concurrent.ConcurrentDictionary<TimeSpan, TaskCompletionSource> _waits = new();

    /// <summary>Completes once a timer of exactly <paramref name="due"/> exists or existed.</summary>
    public Task WaitedForAsync(TimeSpan due) => Signal(due).Task.WaitAsync(ItemHost.Wait, TestContext.Current.CancellationToken);

    public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
    {
        var timer = base.CreateTimer(callback, state, dueTime, period);
        Signal(dueTime).TrySetResult();
        return timer;
    }

    private TaskCompletionSource Signal(TimeSpan due) =>
        _waits.GetOrAdd(due, _ => new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously));
}
