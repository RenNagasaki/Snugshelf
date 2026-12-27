using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Snugshelf.Core.Cleanup;
using Snugshelf.Core.Data;
using Snugshelf.Core.Entities;
using Snugshelf.Core.Jobs;
using Snugshelf.Data;
using Snugshelf.IntegrationTests.Database;
using Snugshelf.IntegrationTests.Metadata;
using Snugshelf.IntegrationTests.Postgres;
using Snugshelf.LibraryTypes.Video;
using Snugshelf.Server.Addons.DataDeletion;
using Snugshelf.Server.Jobs;
using static Snugshelf.IntegrationTests.Cleanup.Rules.RuleHostExtensions;

namespace Snugshelf.IntegrationTests.Addons.DataDeletion;

/// <summary>
/// A started host with the data deletion registered and rows of a removed addon (<see cref="Gone"/>, library type
/// <see cref="GoneType"/>, not registered), of another addon (<see cref="Other"/>) and built-in rows to seed.
/// </summary>
internal sealed class DataDeletionHost : IAsyncDisposable
{
    public const string Gone = "org.example.gone";
    public const string Other = "org.example.other";
    public const string GoneType = "casts";

    public static readonly DateTimeOffset T0 = new(2026, 12, 1, 12, 0, 0, TimeSpan.Zero);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private DataDeletionHost(ItemHost host) => Host = host;

    public ItemHost Host { get; }

    public TestDatabase Db => Host.Db;

    public IAddonDataDeletion Deletion => Host.Host.Services.GetRequiredService<IAddonDataDeletion>();

    public IJobLock Locks => Host.Host.Services.GetRequiredService<IJobLock>();

    public string AddonsRoot => AddonFixtures.AddonsRoot(Db);

    public static async Task<DataDeletionHost> StartAsync(DatabaseKind kind, PostgresFixture postgres, Action<IServiceCollection>? services = null)
    {
        var db = await TestDatabase.CreateAsync(kind, postgres, Ct);
        var host = await AddonFixtures.StartAsync(db, s =>
        {
            s.AddAddonDataDeletion();
            services?.Invoke(s);
        });
        // The seeded queued jobs have no handler: read by the scheduler's start load they would run and fail.
        await host.Host.Services.GetRequiredService<JobScheduler>().Accepting.WaitAsync(Ct);
        return new DataDeletionHost(host);
    }

    public Task<SnugshelfDbContext> ContextAsync() => Host.ContextAsync();

    /// <summary>The state row of <paramref name="addonId"/>; <paramref name="contributes"/> as <c>AddonState.Contributes</c>.</summary>
    public async Task<AddonState> AddStateAsync(string addonId, AddonStatus status = AddonStatus.Missing,
        string? contributes = $$"""{"libraryTypes":["{{GoneType}}"]}""")
    {
        var row = new AddonState
        {
            AddonId = addonId, InstalledVersion = "1.0.0", Enabled = true, Status = status, Contributes = contributes, CreatedAt = T0, UpdatedAt = T0,
        };
        await using var db = await ContextAsync();
        db.AddonStates.Add(row);
        await db.SaveChangesAsync(Ct);
        return row;
    }

    public async Task<T> AddAsync<T>(T entity)
        where T : class
    {
        await using var db = await ContextAsync();
        db.Add(entity);
        await db.SaveChangesAsync(Ct);
        return entity;
    }

    public static Library Library(string type, string name) => new() { Name = name, Type = type, CreatedAt = T0 };

    public static User User(string name) => new() { Name = name, NameKey = name, Role = UserRole.User, CreatedAt = T0 };

    public static ExternalService Service(string addonId, string kind, DateTimeOffset createdAt) => new()
    {
        AddonId = addonId, Kind = kind, Name = kind, BaseUrl = "http://" + kind + ".example.org", SecretEncrypted = "x", CreatedAt = createdAt,
        Points = "request-backend,media-manager",
    };

    public static ExternalServiceTarget Target(Guid serviceId) => new()
    {
        ServiceId = serviceId, ContentKind = ExternalContentKinds.Movie, Name = "Default", Quality = ExternalQuality.Standard, CreatedAt = T0,
    };

    public static ExternalPendingAction Pending(Guid serviceId) => new() { ServiceId = serviceId, ActionKind = "forget", CreatedAt = T0 };

    public static MediaRequest Request(Guid userId, string key, MediaRequestStatus status, Guid? serviceId, Guid? targetId) => new()
    {
        UserId = userId, Kind = DiscoverKind.Movie, CatalogueProvider = "bookdb", CatalogueKey = key, Title = "Title " + key, Status = status,
        ServiceId = serviceId, TargetId = targetId, ExternalEntryKey = serviceId is null ? null : "e-" + key, CreatedAt = T0,
        SentAt = status == MediaRequestStatus.Sent ? T0 : null,
    };

    public static Item Movie(Guid libraryId, string title) => new()
    {
        LibraryId = libraryId, Kind = VideoKinds.Movie, Title = title, SortTitle = title, AddedAt = T0, CreatedAt = T0, UpdatedAt = T0,
    };

    /// <summary>An armed <c>DeleteViaManager</c> rule of <paramref name="libraryId"/> (depends on manager ownership).</summary>
    public async Task<CleanupRule> AddArmedRuleAsync(Guid libraryId)
    {
        var rule = new CleanupRule
        {
            Name = "Old movies", NameKey = Core.Entities.User.NormalizeName("Old movies"), DryRun = false, ArmedAt = T0, GraceDays = 7,
            Action = CleanupAction.DeleteViaManager, Scope = CleanupScope.Movie, Conditions = CleanupConditions.Write(And(AddedOver(30))),
            CreatedAt = T0, ChangedAt = T0,
        };
        await using var db = await ContextAsync();
        db.CleanupRules.Add(rule);
        db.CleanupRuleLibraries.Add(new CleanupRuleLibrary { RuleId = rule.Id, LibraryId = libraryId });
        await db.SaveChangesAsync(Ct);
        return rule;
    }

    /// <summary>An <c>Executing</c> <c>DeleteViaManager</c> candidate that has a file deleted through <paramref name="serviceId"/>.</summary>
    public async Task<CleanupCandidate> AddExecutingCandidateAsync(Item item, Guid serviceId) => await AddAsync(new CleanupCandidate
    {
        ItemId = item.Id, LibraryId = item.LibraryId, Action = CleanupAction.DeleteViaManager, State = CleanupCandidateState.Executing,
        Step = CleanupStep.FilesDeleting, DeleteAt = T0, CreatedAt = T0, ChangedAt = T0,
        FilesDeleted = CleanupFiles.Write([new CleanupDeletedFile(Guid.CreateVersion7(), "/media/movies/a.mkv", 10, "f-1", serviceId, "e-1")]),
    });

    /// <summary>Enqueues the job for <paramref name="target"/> as the admin and waits for one of <paramref name="states"/>.</summary>
    public async Task<Job> RunAsync(AddonDataDeletionTarget target, params JobState[] states)
    {
        var scheduler = Host.Host.Services.GetRequiredService<IJobScheduler>();
        var enqueued = await scheduler.EnqueueAsync(target.JobRequest(Host.AdminId), Ct);
        return await Host.WaitForJobAsync(enqueued.JobId, states);
    }

    public async Task<List<SecurityAudit>> AuditsAsync()
    {
        await using var db = await ContextAsync();
        return [.. (await db.SecurityAudits.AsNoTracking().ToListAsync(Ct)).Where(a => a.Kind == Core.Security.SecurityAuditKind.AddonDataDeleted)
            .OrderBy(a => a.At)];
    }

    public async ValueTask DisposeAsync() => await Host.DisposeAsync();
}
