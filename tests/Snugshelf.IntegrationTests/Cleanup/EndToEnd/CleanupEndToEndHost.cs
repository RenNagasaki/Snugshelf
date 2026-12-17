using System.Net;
using System.Net.Http.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Time.Testing;
using Snugshelf.Cleanup.Api;
using Snugshelf.Core.Cleanup;
using Snugshelf.Core.Data;
using Snugshelf.Core.Entities;
using Snugshelf.Core.Jobs;
using Snugshelf.Core.Libraries;
using Snugshelf.Data;
using Snugshelf.IntegrationTests.Backup;
using Snugshelf.IntegrationTests.Cleanup.ArrDelete;
using Snugshelf.IntegrationTests.Database;
using Snugshelf.IntegrationTests.Metadata;
using Snugshelf.IntegrationTests.Postgres;
using Snugshelf.IntegrationTests.Scanning;
using Snugshelf.LibraryTypes.Video;
using Snugshelf.Scanning.Probing;
using Snugshelf.Server.Libraries;
using Snugshelf.Server.Startup;
using Snugshelf.Server.Tests;

namespace Snugshelf.IntegrationTests.Cleanup.EndToEnd;

/// <summary>
/// Host für die Ende-zu-Ende-Fälle der Lösch-Regeln (Nachzug M4, Review M-11): echter Scanner, echter Matcher, echte Aktionen
/// und echte Unmonitors auf echten temporären Ordnern. Ersetzt sind nur Systemgrenzen: die Uhr (<see cref="FakeTimeProvider"/>),
/// ffprobe (<see cref="FakeProbe"/>) und der Metadaten-Abruf (TMDB, Job ohne Wirkung). Regeln entstehen über die API und
/// werden über <c>arm</c> scharf geschaltet, damit auch die Ordner-Prüfungen echt laufen.
/// </summary>
internal sealed class CleanupEndToEndHost : IAsyncDisposable
{
    /// <summary>Zeitplan, der in Tests nie fällig wird (nur am 29. Februar).</summary>
    public const string NeverInTests = "0 0 29 2 *";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private CleanupEndToEndHost(TestDatabase db) => Db = db;

    public TestDatabase Db { get; }

    public TestHost Host { get; private set; } = null!;

    public HttpClient Client { get; private set; } = null!;

    public FakeTimeProvider Clock { get; } = new(DateTimeOffset.UtcNow);

    public FakeProbe Probe { get; } = new();

    public Guid AdminId { get; } = Guid.CreateVersion7();

    public static async Task<CleanupEndToEndHost> StartAsync(DatabaseKind kind, PostgresFixture postgres)
    {
        var host = new CleanupEndToEndHost(await TestDatabase.CreateAsync(kind, postgres, Ct));
        await host.StartHostAsync();
        await using var db = await host.ContextAsync();
        db.Users.Add(new User { Id = host.AdminId, Name = "admin", NameKey = "admin", Role = UserRole.Admin, CreatedAt = host.Clock.GetUtcNow() });
        await db.SaveChangesAsync(Ct);
        return host;
    }

    public async Task StartHostAsync()
    {
        Host = await Db.StartHostAsync(s =>
        {
            s.AddTestAuth();
            s.AddSingleton<TimeProvider>(Clock);
            s.AddSingleton<IMediaProbe>(Probe);
            s.AddSingleton<IDatabaseProvider>(BackupTestSupport.Provider(Db));
            s.AddSingleton<IJobHandler>(new NoJob(JobKinds.MetadataRefresh));
        }, Ct, ("Library:FileWatcher", "false"));
        Assert.True(Host.ExitCode == ExitCodes.Ok, Host.Messages);
        Client = Host.CreateClient();
    }

    /// <summary>Host beenden, die DB bleibt (für <c>db backup</c>/<c>db restore</c> oder einen Neustart).</summary>
    public async Task StopHostAsync()
    {
        Client.Dispose();
        await Host.DisposeAsync();
    }

    public async Task RestartAsync()
    {
        await StopHostAsync();
        await StartHostAsync();
    }

    public DateTimeOffset Now => Clock.GetUtcNow();

    public T Service<T>() where T : notnull => Host.Services.GetRequiredService<T>();

    public async Task<SnugshelfDbContext> ContextAsync() =>
        await Host.Services.GetRequiredService<IDbContextFactory<SnugshelfDbContext>>().CreateDbContextAsync(Ct);

    public string Folder(string name)
    {
        var path = Path.Combine(Db.Root, "media", name);
        Directory.CreateDirectory(path);
        return path;
    }

    public Task<HttpResponseMessage> SendAsync(HttpMethod method, string url, object? body = null)
    {
        var request = new HttpRequestMessage(method, "/api/v1" + url) { Content = body is null ? null : JsonContent.Create(body, options: ItemHost.Json) };
        request.Headers.Authorization = TestAuth.Admin(AdminId);
        return Client.SendAsync(request, Ct);
    }

    public async Task<T> ReadAsync<T>(HttpResponseMessage response, HttpStatusCode expected = HttpStatusCode.OK)
    {
        Assert.True(response.StatusCode == expected, $"{response.StatusCode}: {await response.Content.ReadAsStringAsync(Ct)}");
        return (await response.Content.ReadFromJsonAsync<T>(ItemHost.Json, Ct))!;
    }

    /// <summary>Filmbibliothek über die API, dann ein Scan über die API (wartet auf sein Ende).</summary>
    public async Task<LibraryView> CreateMovieLibraryAsync(params string[] folders)
    {
        var library = await ReadAsync<LibraryView>(
            await SendAsync(HttpMethod.Post, "/libraries", new { name = "Movies", type = LibraryTypeNames.Movies, folders }), HttpStatusCode.Created);
        await WaitForIdleAsync(JobKinds.Scan);
        var scan = await ReadAsync<JobEnqueueResult>(await SendAsync(HttpMethod.Post, $"/libraries/{library.Id}/scan"), HttpStatusCode.Accepted);
        await WaitForAsync(scan.JobId, JobState.Succeeded);
        return library;
    }

    /// <summary>Regel über die API anlegen und über <c>arm</c> scharf schalten (Ordner-Prüfungen der Aktion laufen echt).</summary>
    public async Task<CleanupRuleView> ArmedRuleAsync(Guid libraryId, CleanupAction action, int graceDays, CleanupConditionNode conditions)
    {
        var created = await ReadAsync<CleanupRuleView>(await SendAsync(HttpMethod.Post, "/cleanup/rules", new CleanupRuleInput(
            Name: "Alt " + action, Scope: CleanupScope.Movie, Action: action, GraceDays: graceDays, Schedule: NeverInTests, LibraryIds: [libraryId],
            Conditions: conditions)), HttpStatusCode.Created);
        var armed = await ReadAsync<CleanupRuleView>(await SendAsync(HttpMethod.Post, $"/cleanup/rules/{created.Id}/arm"));
        Assert.False(armed.DryRun);
        return armed;
    }

    public Task<JobEnqueueResult> EnqueueAsync(JobRequest request) => Service<IJobScheduler>().EnqueueAsync(request, Ct);

    /// <summary>Lauf einer Regel von Hand, wartet auf ein Ende (auch gescheitert oder angehalten).</summary>
    public async Task<Job> RunRuleAsync(Guid ruleId) =>
        await WaitForAsync((await EnqueueAsync(CleanupRunJobParameters.ForRule(ruleId, CleanupRunTrigger.Manual))).JobId,
            JobState.Succeeded, JobState.Failed, JobState.Interrupted, JobState.WaitingForApproval);

    public async Task<Job> WaitForAsync(Guid id, params JobState[] states)
    {
        var deadline = DateTime.UtcNow + ItemHost.Wait;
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

    /// <summary>Wartet, bis kein Job der Art mehr wartet oder läuft.</summary>
    public async Task WaitForIdleAsync(string kind)
    {
        var deadline = DateTime.UtcNow + ItemHost.Wait;
        while (true)
        {
            await using var context = await ContextAsync();
            if (!await context.Jobs.AnyAsync(j => j.Kind == kind && (j.State == JobState.Queued || j.State == JobState.Running), Ct))
                return;
            if (DateTime.UtcNow > deadline)
                Assert.Fail($"Jobs {kind} still active\n{Host.Messages}");
            await Task.Delay(20, Ct);
        }
    }

    /// <summary>Film des Scans nach Titel samt Pfad seiner (einzigen) Datei.</summary>
    public async Task<(Item Item, MediaFile File)> MovieAsync(string title)
    {
        await using var db = await ContextAsync();
        var item = await db.Items.AsNoTracking().SingleAsync(i => i.Kind == VideoKinds.Movie && i.Title == title, Ct);
        var file = await (from version in db.MediaVersions
                          join media in db.MediaFiles on version.Id equals media.MediaVersionId
                          where version.ItemId == item.Id
                          select media).AsNoTracking().SingleAsync(Ct);
        return (item, file);
    }

    public async Task<CleanupCandidate?> ActiveCandidateAsync(Guid itemId)
    {
        await using var db = await ContextAsync();
        return await db.CleanupCandidates.AsNoTracking().Where(c => c.ItemId == itemId).OrderByDescending(c => c.Id).FirstOrDefaultAsync(Ct);
    }

    public async ValueTask DisposeAsync()
    {
        Client.Dispose();
        await Host.DisposeAsync();
        Db.Dispose();
    }
}
