using System.Collections.Concurrent;
using System.Net;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Snugshelf.Core.Data;
using Snugshelf.Core.Entities;
using Snugshelf.Core.Events;
using Snugshelf.Core.Items;
using Snugshelf.Core.Jobs;
using Snugshelf.Core.Security;
using Snugshelf.Data;
using Snugshelf.Data.Items;
using Snugshelf.Data.Lifecycle;
using Snugshelf.Data.Users;
using Snugshelf.Import;
using Snugshelf.Import.Export;
using Snugshelf.IntegrationTests.Database;
using Snugshelf.IntegrationTests.Metadata;
using Snugshelf.IntegrationTests.Postgres;
using Snugshelf.LibraryTypes.Video;
using Snugshelf.Server.Api;

namespace Snugshelf.IntegrationTests.Addons;

/// <summary>
/// Host side of the catalogues of plan <c>m8-addon-loader</c> T2: the domain events <see cref="ItemPurged"/>,
/// <see cref="LibraryDeleted"/> and <see cref="UserDeleted"/> once after the commit and never on rollback, addon job
/// kinds through <see cref="IJobKindCatalog"/>, the start-up slot <see cref="StartupSlots.Addons"/> and the audit kind
/// text in the data export. Both providers.
/// </summary>
public sealed class HostCatalogEventTests(PostgresFixture postgres)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static IDbContextFactory<SnugshelfDbContext> Contexts(ItemHost host) =>
        host.Host.Services.GetRequiredService<IDbContextFactory<SnugshelfDbContext>>();

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task ItemPurged_is_published_once_after_the_commit_and_not_when_the_purge_rolls_back(DatabaseKind kind)
    {
        var failing = new FailingParticipant { FailOn = batch => batch.Reason == PurgeReason.ItemPurge };
        await using var host = await ItemHost.StartAsync(kind, postgres, s => s.AddSingleton<IItemPurgeParticipant>(failing));
        var library = await host.CreateLibraryAsync("Movies", ItemHost.Movies, host.Folder("movies"));
        var movie = await host.AddItemAsync(library.Id, VideoKinds.Movie, "Movie", removedAt: DateTimeOffset.UtcNow);
        var seen = new ConcurrentQueue<(ItemPurged Event, bool ItemStillThere)>();
        var contexts = Contexts(host);
        using var subscription = host.Host.Services.GetRequiredService<IEventBus>().Subscribe<ItemPurged>(e =>
        {
            using var db = contexts.CreateDbContext();
            seen.Enqueue((e, db.Items.Any(i => e.ItemIds.Contains(i.Id))));
        });

        var rolledBack = await host.ReadAsync<JobAccepted>(await host.SendAsync(HttpMethod.Delete, $"/items/{movie.Id}?purge=true"), HttpStatusCode.Accepted);
        await host.WaitForJobAsync(rolledBack.JobId, JobState.Failed);
        var afterRollback = seen.Count;
        failing.FailOn = _ => false;
        var accepted = await host.ReadAsync<JobAccepted>(await host.SendAsync(HttpMethod.Delete, $"/items/{movie.Id}?purge=true"), HttpStatusCode.Accepted);
        await host.WaitForJobAsync(accepted.JobId);

        Assert.Equal(0, afterRollback);
        var (published, itemStillThere) = Assert.Single(seen);
        Assert.Equal([movie.Id], published.ItemIds);
        Assert.Equal((library.Id, false), (published.LibraryId, itemStillThere));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task LibraryDeleted_follows_only_the_committed_final_batch_and_ItemPurged_each_committed_item_batch(DatabaseKind kind)
    {
        var failing = new FailingParticipant { FailOn = batch => batch.Reason == PurgeReason.LibraryDelete && batch.ItemIds.Count == 0 };
        await using var host = await ItemHost.StartAsync(kind, postgres, s => s.AddSingleton<IItemPurgeParticipant>(failing));
        var library = await host.CreateLibraryAsync("Movies", ItemHost.Movies, host.Folder("movies"));
        var one = await host.AddItemAsync(library.Id, VideoKinds.Movie, "One");
        var two = await host.AddItemAsync(library.Id, VideoKinds.Movie, "Two");
        var purged = new ConcurrentQueue<ItemPurged>();
        var deleted = new ConcurrentQueue<(LibraryDeleted Event, bool LibraryStillThere)>();
        var contexts = Contexts(host);
        var bus = host.Host.Services.GetRequiredService<IEventBus>();
        using var onPurged = bus.Subscribe<ItemPurged>(purged.Enqueue);
        using var onDeleted = bus.Subscribe<LibraryDeleted>(e =>
        {
            using var db = contexts.CreateDbContext();
            deleted.Enqueue((e, db.Libraries.Any(l => l.Id == e.LibraryId)));
        });

        var first = await host.ReadAsync<JobAccepted>(await host.SendAsync(HttpMethod.Delete, $"/libraries/{library.Id}"), HttpStatusCode.Accepted);
        await host.WaitForJobAsync(first.JobId, JobState.Failed);
        var deletedAfterRollback = deleted.Count;
        failing.FailOn = _ => false;
        var second = await host.ReadAsync<JobAccepted>(await host.SendAsync(HttpMethod.Delete, $"/libraries/{library.Id}"), HttpStatusCode.Accepted);
        await host.WaitForJobAsync(second.JobId);

        Assert.Equal(0, deletedAfterRollback);
        var batch = Assert.Single(purged);
        Assert.Equal(new[] { one.Id, two.Id }.Order(), batch.ItemIds.Order());
        Assert.Equal(library.Id, batch.LibraryId);
        var (libraryDeleted, libraryStillThere) = Assert.Single(deleted);
        Assert.Equal((library.Id, false), (libraryDeleted.LibraryId, libraryStillThere));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task UserDeleted_is_published_once_after_the_commit_and_not_when_the_deletion_rolls_back(DatabaseKind kind)
    {
        var failing = new FailingDeletionStep { Fail = true };
        await using var host = await ItemHost.StartAsync(kind, postgres, s => s.AddSingleton<IUserDeletionStep>(failing));
        var user = await host.AddUserAsync();
        var seen = new ConcurrentQueue<(UserDeleted Event, bool UserStillThere)>();
        var contexts = Contexts(host);
        using var subscription = host.Host.Services.GetRequiredService<IEventBus>().Subscribe<UserDeleted>(e =>
        {
            using var db = contexts.CreateDbContext();
            seen.Enqueue((e, db.Users.Any(u => u.Id == e.UserId)));
        });

        var rolledBack = await host.SendAsync(HttpMethod.Delete, $"/users/{user}?purgeHistory=false");
        var afterRollback = seen.Count;
        failing.Fail = false;
        var deleted = await host.SendAsync(HttpMethod.Delete, $"/users/{user}?purgeHistory=false");

        Assert.Equal((HttpStatusCode.InternalServerError, 0), (rolledBack.StatusCode, afterRollback));
        Assert.Equal(HttpStatusCode.NoContent, deleted.StatusCode);
        var (published, userStillThere) = Assert.Single(seen);
        Assert.Equal((user, false), (published.UserId, userStillThere));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task An_addon_job_kind_from_the_catalog_runs_through_its_handler_and_an_unregistered_one_is_refused(DatabaseKind kind)
    {
        var addonKind = "org.example.fixture-with-a-longer-id:" + new string('j', 40);
        var handler = new CountingHandler(addonKind);
        await using var host = await ItemHost.StartAsync(kind, postgres, s => s.AddSingleton<IJobKindCatalog>(new OneAddonKind(handler)));
        var scheduler = host.Host.Services.GetRequiredService<IJobScheduler>();

        var enqueued = await scheduler.EnqueueAsync(new JobRequest(addonKind), Ct);
        var job = await host.WaitForJobAsync(enqueued.JobId);
        var unknown = await Record.ExceptionAsync(() => scheduler.EnqueueAsync(new JobRequest("org.example.other:work"), Ct));

        Assert.True(addonKind.Length > 64);
        Assert.Equal((addonKind, 1), (job.Kind, handler.Runs));
        Assert.Equal((true, false, true), (scheduler.CanRun(addonKind), scheduler.CanRun("org.example.other:work"), scheduler.CanRun(JobKinds.Housekeeping)));
        Assert.IsType<ArgumentException>(unknown);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task A_step_in_the_addon_slot_runs_after_the_module_slots(DatabaseKind kind)
    {
        var order = new ConcurrentQueue<string>();
        await using var host = await ItemHost.StartAsync(kind, postgres, s =>
        {
            s.AddSingleton<IStartupStep>(new RecordingStep(StartupSlots.Addons, "a-addon", order));
            s.AddSingleton<IStartupStep>(new RecordingStep(StartupSlots.CleanupRuns, "z-cleanup", order));
            s.AddSingleton<IStartupStep>(new RecordingStep(StartupSlots.Sessions, "z-sessions", order));
        });

        Assert.Equal(["z-sessions", "z-cleanup", "a-addon"], order);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task The_export_writes_the_text_of_core_and_addon_audit_kinds(DatabaseKind kind)
    {
        await using var host = await ItemHost.StartAsync(kind, postgres);
        var user = await host.AddUserAsync();
        var at = DateTimeOffset.UtcNow;
        await using (var db = await host.ContextAsync())
        {
            db.SecurityAudits.AddRange(
                new SecurityAudit { Kind = SecurityAuditKind.PasswordChanged, UserId = user, At = at },
                new SecurityAudit { Kind = SecurityAuditKind.From("org.example.full:token-linked"), UserId = user, At = at.AddSeconds(1) });
            await db.SaveChangesAsync(Ct);
        }

        var export = await host.Host.Services.GetRequiredService<UserExporter>().ExportAsync(user, UserExportScope.Full, Ct);

        Assert.Equal(["PasswordChanged", "org.example.full:token-linked"], export!.SecurityAudit!.Select(a => (string)a["kind"]!));
    }

    private sealed class FailingParticipant : IItemPurgeParticipant
    {
        public Func<PurgeBatch, bool> FailOn { get; set; } = _ => false;

        public string Module => "test-failing";

        public Task<IReadOnlyList<string>> LockKeysAsync(SnugshelfDbContext db, PurgeReason reason, Guid libraryId, CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyList<string>>([]);

        public Task<PurgeRefusal?> CheckAsync(SnugshelfDbContext db, PurgeBatch batch, CancellationToken cancellationToken) =>
            Task.FromResult<PurgeRefusal?>(null);

        public Task<PurgeCounters> ApplyAsync(SnugshelfDbContext db, PurgeBatch batch, CancellationToken cancellationToken) =>
            FailOn(batch) ? throw new InvalidOperationException("participant failed") : Task.FromResult(new PurgeCounters());
    }

    private sealed class FailingDeletionStep : IUserDeletionStep
    {
        public bool Fail { get; set; }

        public IReadOnlyList<string> Tables { get; } = [];

        public int Order => 1000;

        public Task ApplyAsync(SnugshelfDbContext db, UserDeletionContext context, CancellationToken cancellationToken) =>
            Fail ? throw new InvalidOperationException("step failed") : Task.CompletedTask;
    }

    private sealed class CountingHandler(string kind) : IJobHandler
    {
        private int _runs;

        public int Runs => _runs;

        public string Kind => kind;

        public Task RunAsync(IJobContext context, CancellationToken cancellationToken)
        {
            Interlocked.Increment(ref _runs);
            return Task.CompletedTask;
        }
    }

    private sealed class OneAddonKind(IJobHandler handler) : IJobKindCatalog
    {
        public bool IsKnown(string kind) => JobKinds.All.Contains(kind) || kind == handler.Kind;

        public IJobHandler? AddonHandler(string kind) => kind == handler.Kind ? handler : null;
    }

    private sealed class RecordingStep(int slot, string name, ConcurrentQueue<string> order) : IStartupStep
    {
        public int Slot => slot;

        public string Name => name;

        public Task RunAsync(CancellationToken cancellationToken)
        {
            order.Enqueue(name);
            return Task.CompletedTask;
        }
    }
}
