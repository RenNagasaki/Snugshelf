using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Snugshelf.Addons.Abstractions;
using Snugshelf.Addons.Abstractions.Jobs;
using Snugshelf.Addons.Abstractions.Store;
using Snugshelf.Core.Data;
using Snugshelf.Core.Entities;
using Snugshelf.IntegrationTests.Addons.Transactions;
using Snugshelf.IntegrationTests.Database;
using Snugshelf.IntegrationTests.Postgres;
using static Snugshelf.IntegrationTests.Addons.Transactions.TransactionScene;

namespace Snugshelf.IntegrationTests.Addons.UserDeletion;

/// <summary>
/// One <see cref="IAddonTransactions"/> transaction over all five bound services (work package m8-addon-host-services scope
/// 4): store, secret, audit, feed state and a deleted notification go in together or not at all, and nothing else of
/// the addon writes meanwhile. Both providers.
/// </summary>
public sealed class CombinedTransactionTests(PostgresFixture postgres)
{
    private const string Id = "org.example.full";
    private const string FeedEntry = "entry-1";

    private static readonly IReadOnlyList<string> Untouched = ["notification"];

    private static readonly IReadOnlyList<string> Written = [.. Everything, "feed state"];

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static async Task<Guid> AddNotificationAsync(TransactionScene scene)
    {
        await using var db = await scene.Host.ContextAsync();
        var row = new UserNotification { UserId = scene.UserId, Kind = Id + ":note", DedupeKey = "one", CreatedAt = scene.Clock.GetUtcNow() };
        db.UserNotifications.Add(row);
        await db.SaveChangesAsync(Ct);
        return row.Id;
    }

    private static async Task WriteAsync(TransactionScene scene, AddonTransaction bound, Guid notification)
    {
        await scene.WriteAllAsync(bound);
        Assert.Equal(42, (await bound.FeedStates.SetAsync(scene.UserId, FeedEntry, watched: true, positionSeconds: 42, Ct))?.PositionSeconds);
        Assert.Equal(1, await bound.Notifications.DeleteAsync([notification], Ct));
    }

    /// <summary>What is stored outside any transaction: the written rows, and the notification while it is not deleted.</summary>
    private static async Task<List<string>> StoredAsync(TransactionScene scene)
    {
        List<string> stored = [.. await scene.StoredAsync()];
        await using var db = await scene.Host.ContextAsync();
        if (await db.FeedEntryStates.AnyAsync(s => s.UserId == scene.UserId && s.SourceKind == Id && s.ExternalId == FeedEntry && s.PositionSeconds == 42, Ct))
            stored.Add("feed state");
        if (await db.UserNotifications.AnyAsync(n => n.UserId == scene.UserId, Ct))
            stored.Add("notification");
        return stored;
    }

    private static async Task<string> OutcomeAsync(Func<Task> call) => (await Record.ExceptionAsync(call))?.GetType().Name ?? "ok";

    /// <summary>A store write, a job, a notice and a nested transaction of the addon outside the transaction, one outcome each.</summary>
    private static async Task<string[]> OutsideAsync(TransactionScene scene) =>
    [
        await OutcomeAsync(() => scene.Store.SetAsync(Global, "outside", Json("x"), cancellationToken: Ct)),
        await OutcomeAsync(() => scene.Addon.Services.GetRequiredService<IAddonJobScheduler>().EnqueueAsync("work", cancellationToken: Ct)),
        await OutcomeAsync(() => scene.Addon.Services.GetRequiredService<IAddonNotices>().RaiseAsync("outside", cancellationToken: Ct)),
        await OutcomeAsync(() => scene.Addon.Services.GetRequiredService<IAddonTransactions>().RunAsync((_, _) => Task.FromResult(true), Ct)),
    ];

    private static async Task AssertNothingOutsideAsync(TransactionScene scene)
    {
        await using var db = await scene.Host.ContextAsync();
        Assert.False(await db.AddonData.AnyAsync(d => d.AddonId == Id && d.Key == "outside", Ct));
        Assert.False(await db.Jobs.AnyAsync(j => j.Kind == Id + ":work", Ct));
        Assert.False(await db.AdminNotices.AnyAsync(n => n.Code == Id + ".outside", Ct));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task True_stores_everything_and_every_write_outside_the_transaction_is_refused(DatabaseKind kind)
    {
        await using var scene = await StartAsync(kind, postgres);
        var notification = await AddNotificationAsync(scene);
        string[] outside = [];

        var committed = await scene.Transactions.RunAsync(async (bound, _) =>
        {
            await WriteAsync(scene, bound, notification);
            outside = await OutsideAsync(scene);
            return true;
        }, Ct);

        Assert.True(committed);
        Assert.Equal(Enumerable.Repeat(nameof(InvalidOperationException), 4), outside);
        Assert.Equal(Written, await StoredAsync(scene));
        await AssertNothingOutsideAsync(scene);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task False_and_an_exception_leave_nothing_of_it(DatabaseKind kind)
    {
        await using var scene = await StartAsync(kind, postgres);
        var notification = await AddNotificationAsync(scene);
        var failure = new InvalidDataException("from the callback");

        var committed = await scene.Transactions.RunAsync(async (bound, _) =>
        {
            await WriteAsync(scene, bound, notification);
            return false;
        }, Ct);
        var afterFalse = await StoredAsync(scene);
        var thrown = await Record.ExceptionAsync(() => scene.Transactions.RunAsync(async (bound, _) =>
        {
            await WriteAsync(scene, bound, notification);
            throw failure;
        }, Ct));

        Assert.False(committed);
        Assert.Equal(Untouched, afterFalse);
        Assert.Same(failure, thrown);
        Assert.Equal(Untouched, await StoredAsync(scene));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task The_time_limit_leaves_nothing_of_it_and_every_later_call_is_refused(DatabaseKind kind)
    {
        await using var scene = await StartAsync(kind, postgres);
        var notification = await AddNotificationAsync(scene);
        var written = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var late = new TaskCompletionSource<string[]>(TaskCreationOptions.RunContinuationsAsynchronously);

        var running = scene.Transactions.RunAsync(async (bound, _) =>
        {
            await WriteAsync(scene, bound, notification);
            written.SetResult();
            await release.Task;
            late.SetResult(
            [
                await OutcomeAsync(() => bound.Store.SetAsync(Global, "outside", Json("x"), cancellationToken: Ct)),
                await OutcomeAsync(() => bound.Secrets.SetAsync("outside", "x", Ct)),
                await OutcomeAsync(() => bound.Audit.WriteAsync("checked", cancellationToken: Ct)),
                await OutcomeAsync(() => bound.FeedStates.DeleteForUserAsync(scene.UserId, Ct)),
                await OutcomeAsync(() => bound.Notifications.DeleteAsync([notification], Ct)),
                .. await OutsideAsync(scene),
            ]);
            return true;
        }, Ct);
        await Task.WhenAny(written.Task, running).WaitAsync(Ct);
        scene.Clock.Advance(TimeSpan.FromSeconds(IAddonTransactions.MaxSeconds));
        await Assert.ThrowsAsync<TimeoutException>(() => running.WaitAsync(Ct));
        var stored = await StoredAsync(scene);
        release.SetResult();

        Assert.Equal(Untouched, stored);
        Assert.Equal(Enumerable.Repeat(nameof(InvalidOperationException), 9), await late.Task.WaitAsync(Ct));
        Assert.Equal(Untouched, await StoredAsync(scene));
        await AssertNothingOutsideAsync(scene);
    }
}
