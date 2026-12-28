using System.Collections.Concurrent;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Time.Testing;
using Snugshelf.Addons.Abstractions.Events;
using Snugshelf.Addons.Abstractions.Items;
using Snugshelf.Addons.Abstractions.Jobs;
using Snugshelf.Core.Data;
using Snugshelf.Core.Entities;
using Snugshelf.IntegrationTests.Database;
using Snugshelf.IntegrationTests.Metadata;
using Snugshelf.IntegrationTests.Postgres;
using Snugshelf.Server.Tests;

namespace Snugshelf.IntegrationTests.Addons.HostServices;

/// <summary>The small services of work package m8-addon-host-services scope 10: viewer, library change of one user, idle job, first timer run.</summary>
public sealed class SmallServiceTests(PostgresFixture postgres)
{
    private static readonly DateTimeOffset T0 = HostServiceCase.Start;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task The_viewer_has_the_admin_right_of_the_user_and_is_null_for_an_unknown_and_the_system_user(DatabaseKind kind)
    {
        await using var host = await HostServiceCase.StartAsync(postgres, kind, new FakeTimeProvider(T0));
        var users = HostServiceCase.Service<IAddonUsers>(host);
        var user = await host.AddUserAsync();

        Assert.Equal(new AddonViewer(user, false), await users.GetViewerAsync(user, Ct));
        Assert.Equal(new AddonViewer(host.AdminId, true), await users.GetViewerAsync(host.AdminId, Ct));
        Assert.Null(await users.GetViewerAsync(Guid.CreateVersion7(), Ct));
        Assert.Null(await users.GetViewerAsync(SystemUsers.DeletedId, Ct));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task A_library_change_reaches_only_its_user_and_needs_a_library_of_an_own_type(DatabaseKind kind)
    {
        await using var host = await HostServiceCase.StartAsync(postgres, kind, new FakeTimeProvider(T0));
        var events = HostServiceCase.Service<IAddonClientEvents>(host);
        var (anna, ben) = (await host.AddUserAsync(), await host.AddUserAsync());
        var forAnna = (await host.CreateLibraryAsync("Anna", "comics", host.Folder("anna"))).Id;
        var forBen = (await host.CreateLibraryAsync("Ben", "comics", host.Folder("ben"))).Id;
        var forAdmin = (await host.CreateLibraryAsync("Admin", "comics", host.Folder("admin"))).Id;
        var movies = (await host.CreateLibraryAsync("Movies", ItemHost.Movies, host.Folder("movies"))).Id;
        await using (var db = await host.ContextAsync())
        {
            foreach (var library in new[] { forAnna, forBen, forAdmin })
                db.AddRange(new UserLibraryAccess { UserId = anna, LibraryId = library }, new UserLibraryAccess { UserId = ben, LibraryId = library });
            await db.SaveChangesAsync(Ct);
        }
        var annaStream = await RegistryTests.EventsAsync(host, TestAuth.User(anna));
        var benStream = await RegistryTests.EventsAsync(host, TestAuth.User(ben));
        var adminStream = await RegistryTests.EventsAsync(host, TestAuth.Admin(host.AdminId));

        await events.PublishLibraryChangedAsync(Guid.CreateVersion7(), anna, Ct);
        await Assert.ThrowsAsync<ArgumentException>(() => events.PublishLibraryChangedAsync(movies, anna, Ct));
        await events.PublishLibraryChangedAsync(forAnna, anna, Ct);
        await events.PublishLibraryChangedAsync(forBen, ben, Ct);
        await events.PublishLibraryChangedAsync(forAdmin, host.AdminId, Ct);

        // Everyone may see all three libraries, so a wrongly sent event would come first.
        Assert.Equal((forAnna, forBen, forAdmin), (await ChangedAsync(annaStream), await ChangedAsync(benStream), await ChangedAsync(adminStream)));

        static async Task<Guid> ChangedAsync(SseReader reader)
        {
            var item = await reader.ReadEventAsync(Ct);
            while (item.Event != "library-changed")
                item = await reader.ReadEventAsync(Ct);
            return JsonDocument.Parse(item.Data!).RootElement.GetProperty("libraryId").GetGuid();
        }
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task An_idle_enqueue_queues_one_job_until_that_one_ended(DatabaseKind kind)
    {
        await using var host = await HostServiceCase.StartAsync(postgres, kind, new FakeTimeProvider(T0));
        var jobs = HostServiceCase.Service<IAddonJobScheduler>(host);
        var hold = new AddonLockKey(HostServiceCase.Id, HostServiceCaseAddon.Lock, HostServiceCaseAddon.LockRank);
        await using (var db = await host.ContextAsync())
        {
            db.Jobs.Add(new Job { Kind = HostServiceCase.Neighbour + ":" + HostServiceCaseAddon.Job, State = JobState.Running, CreatedAt = T0 });
            await db.SaveChangesAsync(Ct);
        }

        Guid? first, second, whileRunning;
        await using (await HostServiceCase.Service<IAddonLocks>(host).AcquireAsync([hold.Key()], Ct))
        {
            first = await jobs.EnqueueIfIdleAsync(HostServiceCaseAddon.Job, Ct);
            second = await jobs.EnqueueIfIdleAsync(HostServiceCaseAddon.Job, Ct);
            await host.WaitForJobAsync(first!.Value, JobState.Running);
            whileRunning = await jobs.EnqueueIfIdleAsync(HostServiceCaseAddon.Job, Ct);
        }
        await host.WaitForJobAsync(first.Value);
        var next = await jobs.EnqueueIfIdleAsync(HostServiceCaseAddon.Job, Ct);
        await host.WaitForJobAsync(next!.Value);

        Assert.Equal(((Guid?)null, (Guid?)null), (second, whileRunning));
        await using var check = await host.ContextAsync();
        var stored = await check.Jobs.Where(j => j.Kind == HostServiceCase.Id + ":" + HostServiceCaseAddon.Job).Select(j => j.Id).ToListAsync(Ct);
        Assert.Equal(new[] { first.Value, next.Value }.Order(), stored.Order());
        await Assert.ThrowsAsync<ArgumentException>(() => jobs.EnqueueIfIdleAsync("other", Ct));
    }

    [Fact]
    public async Task A_timer_runs_first_after_its_delay_and_then_at_its_interval()
    {
        var clock = new ArmedClock(T0);
        await using var host = await HostServiceCase.StartAsync(postgres, DatabaseKind.Sqlite, clock);

        // Every wait names the due time a loop arms next, so no advance overtakes a run.
        await clock.WaitArmedAsync(HostServiceCaseAddon.LateInterval, 1);
        await clock.WaitArmedAsync(HostServiceCaseAddon.EarlyDelay, 1);
        await clock.WaitArmedAsync(HostServiceCaseAddon.AtOnceInterval, 1);
        clock.Advance(TimeSpan.FromMinutes(3));
        await clock.WaitArmedAsync(HostServiceCaseAddon.EarlyInterval, 1);
        clock.Advance(TimeSpan.FromMinutes(16));
        await clock.WaitArmedAsync(HostServiceCaseAddon.AtOnceInterval, 2);
        clock.Advance(TimeSpan.FromMinutes(1));
        await clock.WaitArmedAsync(HostServiceCaseAddon.EarlyInterval, 2);
        clock.Advance(TimeSpan.FromMinutes(3));
        await clock.WaitArmedAsync(HostServiceCaseAddon.LateInterval, 2);

        Assert.Equal([0d, 19d], await RunsAsync(HostServiceCaseAddon.AtOnce));
        Assert.Equal([3d, 20d], await RunsAsync(HostServiceCaseAddon.Early));
        Assert.Equal([23d], await RunsAsync(HostServiceCaseAddon.Late));

        async Task<List<double>> RunsAsync(string timer) =>
            [.. (await HostServiceCase.StoredAsync<List<DateTimeOffset>>(host, "timer:" + timer) ?? []).Select(at => (at - T0).TotalMinutes)];
    }

    /// <summary>A fake clock that reports how often a wait of a given length was started on it.</summary>
    private sealed class ArmedClock(DateTimeOffset start) : FakeTimeProvider(start)
    {
        private readonly ConcurrentDictionary<(TimeSpan Due, int Count), TaskCompletionSource> _armed = new();
        private readonly ConcurrentDictionary<TimeSpan, int> _counts = new();

        public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
        {
            var timer = base.CreateTimer(callback, state, dueTime, period);
            Source(dueTime, _counts.AddOrUpdate(dueTime, 1, (_, count) => count + 1)).TrySetResult();
            return timer;
        }

        public Task WaitArmedAsync(TimeSpan due, int count) => Source(due, count).Task.WaitAsync(ItemHost.Wait, Ct);

        private TaskCompletionSource Source(TimeSpan due, int count) =>
            _armed.GetOrAdd((due, count), _ => new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously));
    }
}
