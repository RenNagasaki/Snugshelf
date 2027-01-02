using System.Net;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Time.Testing;
using Snugshelf.Cleanup.Api;
using Snugshelf.Core.Cleanup;
using Snugshelf.Core.Data;
using Snugshelf.Core.Entities;
using Snugshelf.Core.Jobs;
using Snugshelf.Core.Paths;
using Snugshelf.Data;
using Snugshelf.Import;
using Snugshelf.Import.Runs;
using Snugshelf.IntegrationTests.Addons.VideoUpgrade;
using Snugshelf.IntegrationTests.Cleanup.Rules;
using Snugshelf.IntegrationTests.Database;
using Snugshelf.IntegrationTests.Import.Plex;
using Snugshelf.IntegrationTests.Metadata;
using Snugshelf.IntegrationTests.Postgres;
using Snugshelf.IntegrationTests.Scanning;
using Snugshelf.Scanning.Probing;
using Snugshelf.Tests.Shared.FirstParty;
using Snugshelf.Tests.Shared.Plex;
using IdleJob = Snugshelf.IntegrationTests.Cleanup.ArrDelete.NoJob;
using static Snugshelf.IntegrationTests.Cleanup.Rules.RuleHostExtensions;

namespace Snugshelf.IntegrationTests.Addons.PlexUnavailable;

/// <summary>How the bundled <c>snugshelf.plex</c> is off.</summary>
public enum PlexOff
{
    /// <summary>Disabled and restarted.</summary>
    AtStart,

    /// <summary>Disabled while the server runs, no restart yet.</summary>
    UntilRestart,

    /// <summary>The image brings a package whose assembly cannot be loaded, installed for the first time at this start.</summary>
    FailedLoad,
}

/// <summary>Every database with every way the addon is off.</summary>
internal sealed class PlexOffStates : TheoryData<DatabaseKind, PlexOff>
{
    public PlexOffStates()
    {
        foreach (var kind in new[] { DatabaseKind.Postgres, DatabaseKind.Sqlite })
        {
            foreach (var off in Enum.GetValues<PlexOff>())
                Add(kind, off);
        }
    }
}

/// <summary>
/// Starts on one database around the switch of the bundled <c>snugshelf.plex</c>, one fake Plex over every start. The Plex
/// source has a schedule and parallel mode and maps library 1 to a movie library with two scanned files; the owner and a
/// home user are mapped, the friend is skipped, and it was imported just now. An armed rule deletes what the home user
/// watched: its candidate <see cref="Due"/> is due, <see cref="Other"/> is no match. An import run waits behind held job slots.
/// </summary>
internal sealed class PlexOffScene : IAsyncDisposable
{
    public const string Schedule = "0 3 * * *";

    private const string DueContent = "video 304";
    private const string OtherContent = "video 885";

    /// <summary>Only on 29 February.</summary>
    private const string Never = "0 0 29 2 *";

    private static readonly Lazy<TestFirstPartyBundle> Broken = new(() => new TestFirstPartyBundle(
        [.. TestFirstPartyBundle.FoldersWithout(AddonFixtures.PlexId), BrokenPlexFolder()]));

    private readonly HeldSlots _slots;
    private readonly Action<IServiceCollection> _services;

    private PlexOffScene(ItemHost host, PlexScenario plex, FakeTimeProvider clock, HeldSlots slots, Action<IServiceCollection> services)
    {
        (Host, Plex, Clock, _slots, _services) = (host, plex, clock, slots, services);
        Folder = host.Folder("movies");
        Due = Path.Combine(Folder, "304.mkv");
        Other = Path.Combine(Folder, "885.mkv");
    }

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public ItemHost Host { get; private set; }

    public IServiceProvider Services => Host.Host.Services;

    public PlexScenario Plex { get; }

    public FakeTimeProvider Clock { get; }

    public string Folder { get; }

    /// <summary>The file of the due candidate.</summary>
    public string Due { get; }

    /// <summary>A file no rule names.</summary>
    public string Other { get; }

    public Guid Library { get; private set; }

    public Guid Source { get; private set; }

    public Guid Owner { get; private set; }

    public Guid HomeUser { get; private set; }

    public Guid Rule { get; private set; }

    public Guid DueItem { get; private set; }

    public Guid Candidate { get; private set; }

    /// <summary>The job of the waiting import run.</summary>
    public Guid QueuedRun { get; private set; }

    /// <summary>Every table when the scene was complete, before anything was switched.</summary>
    public DatabaseRows Before { get; private set; } = null!;

    public static async Task<PlexOffScene> StartAsync(DatabaseKind kind, PostgresFixture postgres)
    {
        var plex = new PlexScenario();
        var clock = new FakeTimeProvider(SnugshelfDbContext.TruncateToMicroseconds(DateTimeOffset.UtcNow));
        var slots = new HeldSlots();
        void Configure(IServiceCollection s)
        {
            s.AddSingleton<TimeProvider>(clock);
            s.AddSingleton<IMediaProbe>(new FakeProbe());
            s.AddSingleton<IJobHandler>(new IdleJob(JobKinds.MetadataRefresh));
            s.AddSingleton<IJobHandler>(new IdleJob(JobKinds.StreamDetails));
            s.AddSingleton<IJobHandler>(slots);
            s.AddSingleton(new ImportRunOptions { ScheduleInterval = TimeSpan.FromDays(40) });
            PlexSeams.Use(s, plex.Server.CreateHandler);
        }

        var db = await TestDatabase.CreateAsync(kind, postgres, Ct);
        var scene = new PlexOffScene(await StartHostAsync(db, Configure, TestFirstPartyBundle.Default), plex, clock, slots, Configure);
        try
        {
            await scene.FillAsync();
            return scene;
        }
        catch
        {
            await scene.DisposeAsync();
            throw;
        }
    }

    private async Task FillAsync()
    {
        await AssertStatusAsync(AddonStatus.Loaded);
        await File.WriteAllTextAsync(Due, DueContent, Ct);
        await File.WriteAllTextAsync(Other, OtherContent, Ct);
        Library = (await Host.CreateLibraryAsync("Movies", ItemHost.Movies, Folder)).Id;
        Assert.Equal(HttpStatusCode.Accepted, (await Host.SendAsync(HttpMethod.Post, $"/libraries/{Library}/scan")).StatusCode);
        await Host.WaitForIdleAsync(JobKinds.Scan);
        Owner = await Host.AddActiveUserAsync(Library, "olaf");
        HomeUser = await Host.AddActiveUserAsync(Library, "jane");

        var source = await Host.ReadAsync<ImportSourceView>(await Host.SendAsync(HttpMethod.Post, "/import/sources",
            new ImportSourceCreate(PlexSeams.Type, "Plex", PlexFakeServer.Url.ToString(), PlexScenario.OwnerToken,
                PathMappings: [new PathMapping("/data/movies/S1", Folder)], Libraries: [new ImportSourceLibraryView("1", Library)],
                Schedule: Schedule, ParallelMode: true)), HttpStatusCode.Created);
        Source = source.Id;
        using (var mapped = await Host.SendAsync(HttpMethod.Put, $"/import/sources/{Source}/accounts", new
        {
            accounts = new[]
            {
                new { sourceAccountKey = PlexScenario.OwnerAccountKey, userId = (Guid?)Owner },
                new { sourceAccountKey = "1001", userId = (Guid?)HomeUser },
                new { sourceAccountKey = "1002", userId = (Guid?)null },
            },
        }))
            Assert.Equal(HttpStatusCode.OK, mapped.StatusCode);
        await RunImportAsync();

        var rule = await Host.CreateRuleAsync(new CleanupRuleInput(Name: "Watched", Scope: CleanupScope.Movie, Action: CleanupAction.DeleteFiles, GraceDays: 7,
            Schedule: Never, LibraryIds: [Library], UserSet: CleanupUserSet.Explicit, Users: [new CleanupRuleUserView(HomeUser, CleanupRuleUserMode.Include)],
            Conditions: And(WatchedByAll())));
        Rule = rule.Id;
        Assert.False((await Host.ReadAsync<CleanupRuleView>(await Host.SendAsync(HttpMethod.Post, $"/cleanup/rules/{Rule}/arm"))).DryRun);
        await RunRuleAsync();
        await using (var db = await Host.ContextAsync())
        {
            DueItem = await (from file in db.MediaFiles join version in db.MediaVersions on file.MediaVersionId equals version.Id
                             where file.Path == Due select version.ItemId).SingleAsync(Ct);
            var candidate = await db.CleanupCandidates.AsNoTracking().SingleAsync(Ct);
            Assert.Equal((DueItem, CleanupCandidateState.Pending), (candidate.ItemId, candidate.State));
            Candidate = candidate.Id;
        }
        Clock.Advance(TimeSpan.FromDays(8));
        await RunImportAsync();

        await QueueRunAsync();
        Before = await DatabaseRows.ReadAsync(Host.Db);
        Plex.Server.Requests.Clear();
    }

    /// <summary>An executed run through the API that succeeds; returns its report.</summary>
    public async Task<ImportRunReport> RunImportAsync()
    {
        var jobId = await StartRunAsync();
        await Host.WaitForJobAsync(jobId);
        var runs = await Host.ReadAsync<List<ImportRunView>>(await Host.SendAsync(HttpMethod.Get, $"/import/runs?importSourceId={Source}"));
        var run = await Host.ReadAsync<ImportRunView>(await Host.SendAsync(HttpMethod.Get, $"/import/runs/{runs.Single(r => r.JobId == jobId).Id}"));
        Assert.Equal(ImportRunStatus.Succeeded, run.Status);
        return run.Report!;
    }

    private async Task<Guid> StartRunAsync() =>
        (await Host.ReadAsync<JsonObject>(await Host.SendAsync(HttpMethod.Post, "/import/runs", new ImportRunCreate(Source, DryRun: false, Watchlist: false)),
            HttpStatusCode.Accepted))["jobId"]!.GetValue<Guid>();

    private async Task QueueRunAsync()
    {
        _slots.Close();
        var scheduler = Services.GetRequiredService<IJobScheduler>();
        for (var i = 0; i < Server.Jobs.JobScheduler.MaxParallel; i++)
        {
            var held = await scheduler.EnqueueAsync(new JobRequest(_slots.Kind, JobTargetTypes.Library, Guid.CreateVersion7()), Ct);
            await Host.WaitForJobAsync(held.JobId, JobState.Running);
        }
        QueuedRun = await StartRunAsync();
        Assert.Equal(JobState.Queued, (await JobAsync(QueuedRun)).State);
    }

    /// <summary>Lets the waiting import run go.</summary>
    public void ReleaseSlots() => _slots.Open();

    /// <summary><c>PUT /addons/snugshelf.plex/enabled</c> without a restart.</summary>
    public async Task SetEnabledAsync(bool enabled)
    {
        using var response = await Host.SendAsync(HttpMethod.Put, $"/addons/{PlexSeams.AddonId}/enabled", new { enabled });
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    /// <summary>
    /// Takes the addon away while the import run waits; the run has ended when this returns, and the requests of the fake hold
    /// everything since the scene was complete. <paramref name="whileStopped"/> only for a state with a restart.
    /// </summary>
    public async Task TurnOffAsync(PlexOff off, Func<SnugshelfDbContext, Task>? whileStopped = null)
    {
        if (off != PlexOff.FailedLoad)
            await SetEnabledAsync(false);
        if (off == PlexOff.UntilRestart)
        {
            Assert.Null(whileStopped);
            ReleaseSlots();
        }
        else
        {
            await Host.StopAsync();
            await using (var db = Host.Db.CreateContexts().CreateDbContext())
            {
                Assert.Equal(JobState.Queued, (await db.Jobs.AsNoTracking().SingleAsync(j => j.Id == QueuedRun, Ct)).State);
                if (off == PlexOff.FailedLoad)
                {
                    // Without a loadable installed version there is nothing to roll back to, as at the first start of the image.
                    await db.AddonStates.Where(a => a.AddonId == PlexSeams.AddonId).ExecuteDeleteAsync(Ct);
                    Directory.Delete(Path.Combine(AddonFixtures.AddonsRoot(Host.Db), PlexSeams.AddonId), recursive: true);
                }
                if (whileStopped is not null)
                    await whileStopped(db);
            }
            ReleaseSlots();
            Host = await StartHostAsync(Host.Db, _services, off == PlexOff.FailedLoad ? Broken.Value : TestFirstPartyBundle.Default);
            await AssertStatusAsync(off == PlexOff.FailedLoad ? AddonStatus.Failed : AddonStatus.Disabled);
            await Host.WaitForIdleAsync(JobKinds.CleanupRun);
        }
        await Host.WaitForJobAsync(QueuedRun, JobState.Failed);
    }

    /// <summary>Undoes <see cref="TurnOffAsync"/>: enabled again, with the restart its state needs, or with the good package.</summary>
    public async Task TurnOnAsync(PlexOff off)
    {
        if (off != PlexOff.FailedLoad)
            await SetEnabledAsync(true);
        if (off == PlexOff.UntilRestart)
            return;
        await Host.StopAsync();
        Host = await StartHostAsync(Host.Db, _services, TestFirstPartyBundle.Default);
        await AssertStatusAsync(AddonStatus.Loaded);
        await Host.WaitForIdleAsync(JobKinds.CleanupRun);
    }

    private static Task<ItemHost> StartHostAsync(TestDatabase db, Action<IServiceCollection> services, TestFirstPartyBundle bundle) =>
        AddonFixtures.StartAsync(db, s =>
        {
            services(s);
            s.UseFirstPartyBundle(bundle);
        }, ("Library:FileWatcher", "false"), ("Jobs:NightlyCron", Never));

    private async Task AssertStatusAsync(AddonStatus expected)
    {
        var state = await AddonFixtures.StateAsync(Host.Db, PlexSeams.AddonId);
        Assert.True(expected == state.Status, $"{state.Status}: {state.Reason}");
    }

    /// <summary>Runs the rule by hand, waits for its job and the scan it may cause, and returns the counters.</summary>
    public async Task<JsonObject> RunRuleAsync()
    {
        var accepted = await Host.ReadAsync<JsonObject>(await Host.SendAsync(HttpMethod.Post, $"/cleanup/rules/{Rule}/run"), HttpStatusCode.Accepted);
        var job = await Host.WaitForJobAsync(accepted["jobId"]!.GetValue<Guid>());
        await Host.WaitForIdleAsync(JobKinds.Scan);
        return JsonNode.Parse(job.Result!)!.AsObject();
    }

    public async Task<Job> JobAsync(Guid id)
    {
        await using var db = await Host.ContextAsync();
        return await db.Jobs.AsNoTracking().SingleAsync(j => j.Id == id, Ct);
    }

    public async Task<CleanupCandidate> CandidateAsync()
    {
        await using var db = await Host.ContextAsync();
        return await db.CleanupCandidates.AsNoTracking().SingleAsync(Ct);
    }

    /// <summary>Status and <c>code</c> of a refused request of the admin or <paramref name="user"/>.</summary>
    public async Task<(HttpStatusCode Status, string? Code)> RefusedAsync(HttpMethod method, string url, object? body = null, Guid? user = null)
    {
        using var response = await Host.SendAsync(method, url, body, user);
        return await ServiceFixtureHost.ProblemAsync(response);
    }

    /// <summary>The path of every file in the library folder with its content.</summary>
    public List<(string Path, string Content)> FilesOnDisk() =>
        [.. Directory.EnumerateFiles(Folder, "*", SearchOption.AllDirectories).Order(StringComparer.Ordinal).Select(f => (f, File.ReadAllText(f)))];

    public List<(string Path, string Content)> BothFiles => [(Due, DueContent), (Other, OtherContent)];

    public List<(string Path, string Content)> OnlyOther => [(Other, OtherContent)];

    public async Task<IReadOnlyList<string>> ChangesAsync() => (await DatabaseRows.ReadAsync(Host.Db)).ChangesSince(Before);

    private static string BrokenPlexFolder()
    {
        var source = BundledAddonPaths.All.Single(f => !TestFirstPartyBundle.FoldersWithout(AddonFixtures.PlexId).Contains(f));
        var folder = Directory.CreateTempSubdirectory("snugshelf-broken-plex-").FullName;
        AppDomain.CurrentDomain.ProcessExit += (_, _) => Directory.Delete(folder, recursive: true);
        foreach (var file in Directory.EnumerateFiles(source, "*", SearchOption.AllDirectories))
        {
            var target = Path.Combine(folder, Path.GetRelativePath(source, file));
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            File.Copy(file, target);
        }
        File.WriteAllText(Path.Combine(folder, "Snugshelf.Addons.Plex.dll"), "no assembly");
        // Another version, so another path: the runtime would reuse the good assembly this process loaded from the same one.
        var manifest = JsonNode.Parse(File.ReadAllText(Path.Combine(folder, "addon.json")))!.AsObject();
        manifest["version"] = "99.0.0";
        File.WriteAllText(Path.Combine(folder, "addon.json"), manifest.ToJsonString());
        return folder;
    }

    public ValueTask DisposeAsync()
    {
        ReleaseSlots();
        return Host.DisposeAsync();
    }

    /// <summary>A job that ends at once, or while closed holds its slot until <see cref="Open"/> or the stop of the host.</summary>
    private sealed class HeldSlots : IJobHandler
    {
        private volatile TaskCompletionSource _open = Opened();

        public string Kind => JobKinds.Trickplay;

        public Task RunAsync(IJobContext context, CancellationToken cancellationToken) => _open.Task.WaitAsync(cancellationToken);

        public void Close() => _open = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        public void Open() => _open.TrySetResult();

        private static TaskCompletionSource Opened()
        {
            var source = new TaskCompletionSource();
            source.SetResult();
            return source;
        }
    }
}
