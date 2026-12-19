using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Time.Testing;
using Snugshelf.Cleanup.Actions;
using Snugshelf.Core.Cleanup;
using Snugshelf.Core.Data;
using Snugshelf.Core.Entities;
using Snugshelf.Core.Import;
using Snugshelf.Core.Jobs;
using Snugshelf.Core.Libraries;
using Snugshelf.Data;
using Snugshelf.IntegrationTests.Database;
using Snugshelf.IntegrationTests.Postgres;
using Snugshelf.LibraryTypes.Video;
using Snugshelf.Server.Startup;
using Snugshelf.Server.Tests;

namespace Snugshelf.IntegrationTests.Cleanup.Candidates;

/// <summary>
/// Host für die Läufe und Kandidaten (Plan <c>m4-candidates</c>): Fake-Uhr, Bibliothek und Items direkt in der DB (kein Scan),
/// und an den Verträgen der anderen Pläne eigene Fakes: <see cref="FakeMatcher"/> (<c>m4-rules</c>), <see cref="FakeAction"/>
/// je Aktion (<c>m4-actions</c>, <c>m4-arr-delete</c>), <see cref="FakeUnmonitors"/> (R-N5) und <see cref="FakeHistorySync"/>
/// (Import, D21). Die Fakes überleben <see cref="RestartAsync"/>.
/// </summary>
internal sealed class CandidateHost : IAsyncDisposable
{
    public static readonly TimeSpan Wait = TimeSpan.FromSeconds(30);

    /// <summary>
    /// Zeitplan der Test-Regeln: nur am 29. Februar. Sonst stellte der Zeitplan beim Vorstellen der Uhr (Standard täglich 04:00)
    /// eigene Läufe neben denen des Tests ein.
    /// </summary>
    public const string NeverInTests = "0 0 29 2 *";

    public static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        Converters = { new System.Text.Json.Serialization.JsonStringEnumConverter(JsonNamingPolicy.CamelCase) },
    };

    private readonly Action<IServiceCollection>? _services;

    private CandidateHost(TestDatabase db, Action<IServiceCollection>? services)
    {
        Db = db;
        _services = services;
        Clock = new FakeTimeProvider(SnugshelfDbContext.TruncateToMicroseconds(DateTimeOffset.UtcNow));
    }

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public TestDatabase Db { get; }

    public TestHost Host { get; private set; } = null!;

    public HttpClient Client { get; private set; } = null!;

    public FakeTimeProvider Clock { get; }

    public DateTimeOffset Now => Clock.GetUtcNow();

    public Guid AdminId { get; } = Guid.CreateVersion7();

    public FakeMatcher Matcher { get; } = new();

    public FakeUnmonitors Unmonitors { get; } = new();

    public FakeHistorySync Sync { get; } = new();

    public Dictionary<CleanupAction, FakeAction> Actions { get; } = new()
    {
        [CleanupAction.DeleteFiles] = new FakeAction(CleanupAction.DeleteFiles),
        [CleanupAction.MoveToTrash] = new FakeAction(CleanupAction.MoveToTrash),
        [CleanupAction.DeleteViaManager] = new FakeAction(CleanupAction.DeleteViaManager),
    };

    public static async Task<CandidateHost> StartAsync(DatabaseKind kind, PostgresFixture postgres, Action<IServiceCollection>? services = null)
    {
        var db = await TestDatabase.CreateAsync(kind, postgres, Ct);
        var host = new CandidateHost(db, services);
        await host.StartHostAsync();
        await using var context = await host.ContextAsync();
        context.Users.Add(new User { Id = host.AdminId, Name = "admin", NameKey = "admin", Role = UserRole.Admin, CreatedAt = host.Now });
        await context.SaveChangesAsync(Ct);
        return host;
    }

    private async Task StartHostAsync()
    {
        Host = await Db.StartHostAsync(s =>
        {
            s.AddTestAuth();
            s.AddSingleton<TimeProvider>(Clock);
            s.AddSingleton<ICleanupMatcher>(Matcher);
            s.AddSingleton<ICleanupUnmonitors>(Unmonitors);
            s.AddSingleton<IHistorySync>(Sync);
            foreach (var action in Actions.Values)
                s.AddSingleton<ICleanupAction>(action);
            _services?.Invoke(s);
        }, Ct);
        Assert.True(Host.ExitCode == ExitCodes.Ok, Host.Messages);
        Client = Host.CreateClient();
    }

    /// <summary>Host beenden und auf derselben DB neu starten (Startschritte 12 und 15, wartende Jobs bleiben liegen).</summary>
    public async Task RestartAsync()
    {
        Client.Dispose();
        await Host.DisposeAsync();
        await StartHostAsync();
    }

    public T Service<T>() where T : notnull => Host.Services.GetRequiredService<T>();

    public async Task<SnugshelfDbContext> ContextAsync() =>
        await Host.Services.GetRequiredService<IDbContextFactory<SnugshelfDbContext>>().CreateDbContextAsync(Ct);

    public Task<HttpResponseMessage> SendAsync(HttpMethod method, string url, object? body = null, Guid? userId = null)
    {
        var request = new HttpRequestMessage(method, "/api/v1" + url) { Content = body is null ? null : JsonContent.Create(body) };
        // The role comes from the token (D43, D138): an admin added by AddUserAsync signs in as admin.
        request.Headers.Authorization = userId is { } id && id != AdminId && !_adminIds.ContainsKey(id) ? TestAuth.User(id) : TestAuth.Admin(userId ?? AdminId);
        return Client.SendAsync(request, Ct);
    }

    public async Task<T> ReadAsync<T>(HttpResponseMessage response, HttpStatusCode expected = HttpStatusCode.OK)
    {
        Assert.True(response.StatusCode == expected, $"{response.StatusCode}: {await response.Content.ReadAsStringAsync(Ct)}");
        return (await response.Content.ReadFromJsonAsync<T>(Json, Ct))!;
    }

    public static async Task<string> CodeAsync(HttpResponseMessage response) =>
        JsonDocument.Parse(await response.Content.ReadAsStringAsync(Ct)).RootElement.GetProperty("code").GetString()!;

    /// <summary>Bibliothek mit einem Ordner, der eine Datei enthält (Mount-Check), ohne Scan.</summary>
    public async Task<Library> AddLibraryAsync(string name = "Movies", bool withFile = true)
    {
        var path = Path.Combine(Db.Root, "media", name + "-" + Guid.NewGuid().ToString("N")[..6]);
        Directory.CreateDirectory(path);
        if (withFile)
            await File.WriteAllTextAsync(Path.Combine(path, "present.txt"), "x", Ct);
        var library = new Library { Name = name, Type = LibraryTypeNames.Movies, CreatedAt = Now };
        await using var db = await ContextAsync();
        db.Libraries.Add(library);
        db.LibraryFolders.Add(new LibraryFolder { LibraryId = library.Id, Path = path, InitialScanCompletedAt = Now });
        await db.SaveChangesAsync(Ct);
        return library;
    }

    public async Task<Item> AddItemAsync(Guid libraryId, string title, ItemKind? kind = null, Guid? parentId = null, int? ageRating = null)
    {
        var item = new Item
        {
            LibraryId = libraryId, ParentId = parentId, Kind = kind ?? VideoKinds.Movie, Title = title, SortTitle = title, AddedAt = Now, AddedAtSource = AddedAtSource.Scan,
            CreatedAt = Now, UpdatedAt = Now, EffectiveAgeRating = ageRating,
        };
        await using var db = await ContextAsync();
        db.Items.Add(item);
        await db.SaveChangesAsync(Ct);
        return item;
    }

    public async Task<CleanupRule> AddRuleAsync(Guid libraryId, string name, CleanupAction action = CleanupAction.DeleteFiles, int graceDays = 7,
        bool dryRun = false, Action<CleanupRule>? configure = null)
    {
        var rule = new CleanupRule
        {
            Name = name, NameKey = User.NormalizeName(name), DryRun = dryRun, Action = action, GraceDays = graceDays, Scope = CleanupScope.Movie,
            CreatedAt = Now, ChangedAt = Now, Schedule = NeverInTests,
        };
        configure?.Invoke(rule);
        await using var db = await ContextAsync();
        db.CleanupRules.Add(rule);
        db.CleanupRuleLibraries.Add(new CleanupRuleLibrary { RuleId = rule.Id, LibraryId = libraryId });
        await db.SaveChangesAsync(Ct);
        return rule;
    }

    public async Task<Guid> AddUserAsync(UserRole role = UserRole.User, int? maxKeepMarks = null, int? maxAge = null, params Guid[] libraries)
    {
        await using var db = await ContextAsync();
        var name = "u" + Guid.NewGuid().ToString("N")[..8];
        var user = new User { Name = name, NameKey = User.NormalizeName(name), Role = role, CreatedAt = Now, MaxKeepMarks = maxKeepMarks, MaxAge = maxAge };
        db.Users.Add(user);
        foreach (var library in libraries)
            db.UserLibraryAccess.Add(new UserLibraryAccess { UserId = user.Id, LibraryId = library });
        await db.SaveChangesAsync(Ct);
        if (role == UserRole.Admin)
            _adminIds.TryAdd(user.Id, 0);
        return user.Id;
    }

    private readonly System.Collections.Concurrent.ConcurrentDictionary<Guid, byte> _adminIds = new();

    public Task<JobEnqueueResult> EnqueueAsync(JobRequest request) => Service<IJobScheduler>().EnqueueAsync(request, Ct);

    /// <summary>Lauf einer Regel von Hand, wartet auf das Ende (oder <paramref name="states"/>).</summary>
    public async Task<Job> RunRuleAsync(Guid ruleId, params JobState[] states) =>
        await WaitForAsync((await EnqueueAsync(CleanupRunJobParameters.ForRule(ruleId, CleanupRunTrigger.Manual))).JobId,
            states.Length == 0 ? [JobState.Succeeded, JobState.Failed, JobState.Interrupted, JobState.WaitingForApproval] : states);

    public async Task<Job> RunTriggerAsync(CleanupRunTrigger trigger) =>
        await WaitForAsync((await EnqueueAsync(CleanupRunJobParameters.ForTrigger(trigger))).JobId, JobState.Succeeded, JobState.Failed, JobState.Interrupted);

    public async Task<Job> WaitForAsync(Guid id, params JobState[] states)
    {
        var deadline = DateTime.UtcNow + Wait;
        while (true)
        {
            await using var context = await ContextAsync();
            var job = await context.Jobs.AsNoTracking().SingleAsync(j => j.Id == id, Ct);
            if (states.Contains(job.State) && (job.State != JobState.WaitingForApproval || job.StartedAt is not null))
                return job;
            if (DateTime.UtcNow > deadline)
                Assert.Fail($"Job {job.Kind} {id} stayed {job.State} ({job.Error}), expected {string.Join("/", states)}\n{Host.Messages}");
            await Task.Delay(20, Ct);
        }
    }

    public async Task<CleanupCandidate> CandidateAsync(Guid itemId)
    {
        await using var db = await ContextAsync();
        return await db.CleanupCandidates.AsNoTracking().Where(c => c.ItemId == itemId).OrderByDescending(c => c.Id).FirstAsync(Ct);
    }

    public async Task<List<CleanupCandidate>> CandidatesAsync()
    {
        await using var db = await ContextAsync();
        return await db.CleanupCandidates.AsNoTracking().OrderBy(c => c.Id).ToListAsync(Ct);
    }

    public async Task<CleanupRun> RunOfJobAsync(Guid jobId)
    {
        await using var db = await ContextAsync();
        return await db.CleanupRuns.AsNoTracking().SingleAsync(r => r.JobId == jobId, Ct);
    }

    public async ValueTask DisposeAsync()
    {
        Client.Dispose();
        await Host.DisposeAsync();
        Db.Dispose();
    }
}

/// <summary>
/// Fake für <see cref="ICleanupMatcher"/>: je Regel eine Menge getroffener Items (Titel, Bytes), die der Test ändert.
/// <see cref="OnRecheck"/> läuft bei jeder Prüfung mit Item-Liste (erneute Prüfung vor dem Löschen).
/// </summary>
internal sealed class FakeMatcher : ICleanupMatcher
{
    private readonly ConcurrentDictionary<Guid, ConcurrentDictionary<Guid, (Guid LibraryId, long Bytes)>> _hits = new();

    public ConcurrentQueue<(Guid RuleId, IReadOnlyCollection<Guid>? ItemIds)> Calls { get; } = new();

    public Func<CleanupRule, IReadOnlyCollection<Guid>, Task>? OnRecheck { get; set; }

    public void Hit(Guid ruleId, Guid libraryId, Guid itemId, long bytes = 1000) => _hits.GetOrAdd(ruleId, _ => new())[itemId] = (libraryId, bytes);

    public void Miss(Guid ruleId, Guid itemId) => _hits.GetOrAdd(ruleId, _ => new()).TryRemove(itemId, out _);

    public async Task<IReadOnlyList<CleanupMatch>> MatchAsync(CleanupRule rule, IReadOnlyCollection<Guid>? itemIds, CancellationToken cancellationToken)
    {
        Calls.Enqueue((rule.Id, itemIds));
        if (itemIds is not null && OnRecheck is { } hook)
            await hook(rule, itemIds);
        var hits = _hits.GetOrAdd(rule.Id, _ => new());
        return [.. hits.Where(h => itemIds is null || itemIds.Contains(h.Key)).OrderBy(h => h.Key)
            .Select(h => new CleanupMatch(h.Key, null, h.Value.LibraryId, "Title " + h.Key.ToString("N")[..6], h.Value.Bytes, ["fake"], []))];
    }
}

/// <summary>
/// Fake-Aktion: <c>PrepareAsync</c> liefert <see cref="PlanBytes"/> (oder <see cref="PlanFailure"/>), jeder Schritt meldet eine
/// gelöschte Datei (<c>FilesDeleting</c> → <c>FilesDeleted</c> → <c>Done</c>). <see cref="ThrowAtStep"/> wirft einmal vor dem
/// Schritt, <see cref="FailWith"/> scheitert im ersten Schritt. Merkt sich jeden Aufruf mit dem Stand.
/// </summary>
internal sealed class FakeAction(CleanupAction action) : ICleanupAction
{
    public CleanupAction Action => action;

    public long PlanBytes { get; set; } = 1000;

    public string? PlanFailure { get; set; }

    public CleanupStep? ThrowAtStep { get; set; }

    /// <summary><see cref="ThrowAtStep"/> bleibt nach dem Wurf gesetzt (jeder Versuch stürzt ab).</summary>
    public bool KeepThrowing { get; set; }

    public string? FailWith { get; set; }

    public ConcurrentQueue<(Guid CandidateId, CleanupStep Step, int Files)> Steps { get; } = new();

    public ConcurrentQueue<Guid> Prepared { get; } = new();

    public Task<string?> CheckArmAsync(CleanupArmContext context, CancellationToken cancellationToken) => Task.FromResult<string?>(null);

    public Task<CleanupPlan> PrepareAsync(CleanupExecution execution, CancellationToken cancellationToken)
    {
        Prepared.Enqueue(execution.CandidateId);
        return Task.FromResult(PlanFailure is { } code ? CleanupPlan.Fail(code, "fake") : new CleanupPlan([], PlanBytes));
    }

    public Task<CleanupStepResult> ExecuteStepAsync(CleanupExecution execution, CleanupPlan plan, CancellationToken cancellationToken)
    {
        Steps.Enqueue((execution.CandidateId, execution.Step, execution.FilesDeleted.Count));
        if (ThrowAtStep == execution.Step)
        {
            if (!KeepThrowing)
                ThrowAtStep = null;
            throw new IOException("fake failure");
        }
        if (FailWith is { } code)
            return Task.FromResult(CleanupStepResult.Fail(code, "fake"));
        var file = new CleanupDeletedFile(DeterministicId(execution.CandidateId, execution.Step), "/media/" + execution.Step + ".mkv", 400);
        return Task.FromResult(execution.Step switch
        {
            CleanupStep.None => new CleanupStepResult(CleanupStep.FilesDeleting, [file]),
            CleanupStep.FilesDeleting => new CleanupStepResult(CleanupStep.FilesDeleted, [file]),
            _ => CleanupStepResult.Done,
        });
    }

    /// <summary>Gleiche Datei-ID für denselben Kandidaten und Schritt (idempotente Wiederholung).</summary>
    private static Guid DeterministicId(Guid candidate, CleanupStep step)
    {
        var bytes = candidate.ToByteArray();
        bytes[0] ^= (byte)(step + 1);
        return new Guid(bytes);
    }
}

/// <summary>Fake für <see cref="ICleanupUnmonitors"/> (R-N5): zählt die Aufrufe, meldet nichts offen.</summary>
internal sealed class FakeUnmonitors : ICleanupUnmonitors
{
    private int _calls;

    public int Calls => _calls;

    public Task<CleanupUnmonitorOutcome> ProcessPendingAsync(CancellationToken cancellationToken)
    {
        Interlocked.Increment(ref _calls);
        return Task.FromResult(new CleanupUnmonitorOutcome(1, 0, 0));
    }
}

/// <summary>Fake für <see cref="IHistorySync"/> (D21): Ergebnis per Delegat, Standard keine Quelle.</summary>
internal sealed class FakeHistorySync : IHistorySync
{
    public Func<IReadOnlyCollection<Guid>, Task<IReadOnlyList<HistorySyncResult>>> Handler { get; set; } = _ => Task.FromResult<IReadOnlyList<HistorySyncResult>>([]);

    public ConcurrentQueue<IReadOnlyCollection<Guid>> Calls { get; } = new();

    public Task<IReadOnlyList<HistorySyncResult>> SyncItemsAsync(IReadOnlyCollection<Guid> itemIds, CancellationToken cancellationToken)
    {
        Calls.Enqueue(itemIds);
        return Handler(itemIds);
    }
}
