using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Time.Testing;
using Snugshelf.Core.Data;
using Snugshelf.Core.Entities;
using Snugshelf.Core.Jobs;
using Snugshelf.Data;
using Snugshelf.Data.Housekeeping;
using Snugshelf.IntegrationTests.Database;
using Snugshelf.IntegrationTests.Postgres;
using Snugshelf.Server.Startup;
using Snugshelf.Server.Tests;

namespace Snugshelf.IntegrationTests.Housekeeping;

/// <summary>
/// Host für <c>housekeeping</c> und <c>db-maintenance</c>: Fake-Clock (die Fristen rechnen ab <see cref="Now"/>), kleine
/// Batches (<see cref="BatchSize"/>, so laufen Schritte über mehrere Transaktionen), kurze Lock-Wartezeit. Zeilen legen die
/// Tests direkt in der DB an.
/// </summary>
internal sealed class HousekeepingHost : IAsyncDisposable
{
    public const int BatchSize = 2;

    public static readonly TimeSpan Wait = TimeSpan.FromSeconds(30);

    private readonly Action<IServiceCollection>? _services;
    private readonly TimeSpan _lockWait;

    private HousekeepingHost(TestDatabase db, Action<IServiceCollection>? services, TimeSpan lockWait)
    {
        Db = db;
        _services = services;
        _lockWait = lockWait;
        Clock = new FakeTimeProvider(SnugshelfDbContext.TruncateToMicroseconds(DateTimeOffset.UtcNow));
    }

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public TestDatabase Db { get; }

    public TestHost Host { get; private set; } = null!;

    public FakeTimeProvider Clock { get; }

    public DateTimeOffset Now => Clock.GetUtcNow();

    public static async Task<HousekeepingHost> StartAsync(DatabaseKind kind, PostgresFixture postgres, Action<IServiceCollection>? services = null,
        TimeSpan? lockWait = null)
    {
        var db = await TestDatabase.CreateAsync(kind, postgres, Ct);
        var host = new HousekeepingHost(db, services, lockWait ?? TimeSpan.FromMilliseconds(200));
        await host.StartHostAsync();
        return host;
    }

    public async Task StartHostAsync()
    {
        Host = await Db.StartHostAsync(s =>
        {
            s.AddTestAuth();
            s.AddSingleton<TimeProvider>(Clock);
            s.RemoveAll<HousekeepingOptions>();
            s.AddSingleton(new HousekeepingOptions { BatchSize = BatchSize, LockWait = _lockWait });
            _services?.Invoke(s);
        }, Ct);
        Assert.True(Host.ExitCode == ExitCodes.Ok, Host.Messages);
    }

    /// <summary>Host beenden und auf derselben DB neu starten (Startschritt 15 mit den Wiederaufnahmen).</summary>
    public async Task RestartAsync()
    {
        await Host.DisposeAsync();
        await StartHostAsync();
    }

    public async Task<SnugshelfDbContext> ContextAsync() =>
        await Host.Services.GetRequiredService<IDbContextFactory<SnugshelfDbContext>>().CreateDbContextAsync(Ct);

    public async Task SeedAsync(Action<SnugshelfDbContext> seed)
    {
        await using var context = await ContextAsync();
        seed(context);
        await context.SaveChangesAsync(Ct);
    }

    public Task<JobEnqueueResult> EnqueueAsync(string kind) =>
        Host.Services.GetRequiredService<IJobScheduler>().EnqueueAsync(new JobRequest(kind), Ct);

    /// <summary>Stellt den Job ein und wartet auf sein Ende.</summary>
    public async Task<Job> RunAsync(string kind) => await WaitFinishedAsync((await EnqueueAsync(kind)).JobId);

    public async Task<Job> WaitFinishedAsync(Guid id) =>
        await WaitForAsync(id, JobState.Succeeded, JobState.Failed, JobState.Interrupted);

    public async Task<Job> WaitForAsync(Guid id, params JobState[] states)
    {
        var deadline = DateTime.UtcNow + Wait;
        while (true)
        {
            await using var context = await ContextAsync();
            var job = await context.Jobs.AsNoTracking().SingleAsync(j => j.Id == id, Ct);
            if (states.Contains(job.State))
                return job;
            if (DateTime.UtcNow > deadline)
                Assert.Fail($"Job {id} stayed {job.State}, expected {string.Join("/", states)}");
            await Task.Delay(20, Ct);
        }
    }

    public static IReadOnlyDictionary<string, long> Result(Job job) =>
        JobResults.Read(job.Result) ?? throw new InvalidOperationException($"Job {job.Id} has no result.");

    public async ValueTask DisposeAsync()
    {
        await Host.DisposeAsync();
        Db.Dispose();
    }
}
