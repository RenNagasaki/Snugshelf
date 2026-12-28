using System.Runtime.CompilerServices;
using Microsoft.EntityFrameworkCore;
using Snugshelf.Addons.Abstractions.Store;
using Snugshelf.Core.Data;
using Snugshelf.IntegrationTests.Database;
using Snugshelf.IntegrationTests.Postgres;
using Snugshelf.Server.Tests;
using static Snugshelf.IntegrationTests.Addons.Transactions.TransactionScene;

namespace Snugshelf.IntegrationTests.Addons.Transactions;

/// <summary>
/// <see cref="IAddonTransactions"/> over store, secrets and audit (work package m8-addon-host-services scope 4): commit,
/// rollback, the ten seconds on the fake clock, the caller's cancellation and what a late callback may still do. Both providers.
/// </summary>
public sealed class AddonTransactionTests(PostgresFixture postgres)
{
    private static readonly TimeSpan Limit = TimeSpan.FromSeconds(10);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static TaskCompletionSource Signal() => new(TaskCreationOptions.RunContinuationsAsynchronously);

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task True_commits_every_write_and_none_is_visible_before(DatabaseKind kind)
    {
        await using var scene = await StartAsync(kind, postgres);
        (string? App, string? Token) read = default;
        IReadOnlyList<string>? outside = null;

        var committed = await scene.Addon.Transactions.RunAsync(async (bound, ct) =>
        {
            await scene.WriteAllAsync(bound);
            read = (await bound.Secrets.GetAsync("app", ct), await bound.Secrets.GetForUserAsync(scene.UserId, "token", ct));
            outside = await scene.StoredAsync();
            return true;
        }, Ct);

        Assert.True(committed);
        Assert.Equal(("app-secret", "user-secret"), read);
        Assert.Equal([], outside!);
        Assert.Equal(Everything, await scene.StoredAsync());
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task False_and_an_exception_leave_nothing_and_bring_deleted_secrets_back(DatabaseKind kind)
    {
        await using var scene = await StartAsync(kind, postgres);
        await scene.Secrets.SetAsync("old", "kept", Ct);
        await scene.Secrets.SetForUserAsync(scene.UserId, "old", "kept too", Ct);
        var failure = new InvalidDataException("from the callback");

        var committed = await scene.Transactions.RunAsync(async (bound, ct) =>
        {
            await scene.WriteAllAsync(bound);
            Assert.True(await bound.Secrets.DeleteAsync("old", ct));
            Assert.True(await bound.Secrets.DeleteForUserAsync(scene.UserId, "old", ct));
            Assert.Null(await bound.Secrets.GetAsync("old", ct));
            return false;
        }, Ct);
        var afterFalse = await scene.StoredAsync();
        var thrown = await Record.ExceptionAsync(() => scene.Transactions.RunAsync(async (bound, _) =>
        {
            await scene.WriteAllAsync(bound);
            throw failure;
        }, Ct));

        Assert.False(committed);
        Assert.Equal([], afterFalse);
        Assert.Same(failure, thrown);
        Assert.Equal([], await scene.StoredAsync());
        Assert.Equal(("kept", "kept too"), (await scene.Secrets.GetAsync("old", Ct), await scene.Secrets.GetForUserAsync(scene.UserId, "old", Ct)));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Ten_seconds_roll_back_and_a_callback_running_on_stays_refused(DatabaseKind kind)
    {
        await using var scene = await StartAsync(kind, postgres);
        var (written, release) = (Signal(), Signal());
        var late = new TaskCompletionSource<(Type? Bound, Type? Unbound, Type? Nested, bool Cancelled)>(TaskCreationOptions.RunContinuationsAsynchronously);

        var running = scene.Transactions.RunAsync(async (bound, ct) =>
        {
            await scene.WriteAllAsync(bound);
            written.SetResult();
            await release.Task;
            late.SetResult((
                (await Record.ExceptionAsync(() => bound.Store.SetAsync(Global, "late", Json("x"), cancellationToken: Ct)))?.GetType(),
                (await Record.ExceptionAsync(() => scene.Secrets.SetAsync("late", "x", Ct)))?.GetType(),
                (await Record.ExceptionAsync(() => scene.Transactions.RunAsync((_, _) => Task.FromResult(true), Ct)))?.GetType(),
                ct.IsCancellationRequested));
            return true;
        }, Ct);
        await written.Task.WaitAsync(Ct);
        scene.Clock.Advance(Limit - TimeSpan.FromMilliseconds(1));
        var endedEarly = running.IsCompleted;
        scene.Clock.Advance(TimeSpan.FromMilliseconds(1));
        await Assert.ThrowsAsync<TimeoutException>(() => running.WaitAsync(Ct));
        var stored = await scene.StoredAsync();
        release.SetResult();

        Assert.False(endedEarly);
        Assert.Equal([], stored);
        Assert.Equal((typeof(InvalidOperationException), typeof(InvalidOperationException), typeof(InvalidOperationException), true), await late.Task.WaitAsync(Ct));
        Assert.Null(await scene.Store.GetAsync(Global, "late", Ct));
        Assert.Null(await scene.Secrets.GetAsync("late", Ct));
        Assert.Equal([], await scene.StoredAsync());
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task A_callback_that_blocks_its_thread_does_not_hold_the_caller_beyond_the_limit(DatabaseKind kind)
    {
        await using var scene = await StartAsync(kind, postgres);
        using var release = new ManualResetEventSlim();
        var (entered, ended) = (Signal(), Signal());

        var running = scene.Transactions.RunAsync((_, _) =>
        {
            entered.SetResult();
            release.Wait(Ct);
            ended.SetResult();
            return Task.FromResult(true);
        }, Ct);
        await entered.Task.WaitAsync(Ct);
        scene.Clock.Advance(Limit);
        var thrown = await Record.ExceptionAsync(() => running.WaitAsync(Ct));
        var written = await scene.Store.SetAsync(Global, "free", Json("x"), cancellationToken: Ct);
        release.Set();
        await ended.Task.WaitAsync(Ct);

        Assert.IsType<TimeoutException>(thrown);
        Assert.Equal(AddonStoreStatus.Ok, written.Status);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task The_time_limit_waits_for_the_running_database_call(DatabaseKind kind)
    {
        await using var scene = await StartAsync(kind, postgres);
        await using var db = await scene.Host.ContextAsync();
        await using var transaction = await db.Database.BeginTransactionAsync(Ct);
        using var release = new ManualResetEventSlim();
        var (inCall, cancelled) = (Signal(), Signal());
        db.SavingChanges += (_, _) =>
        {
            inCall.SetResult();
            release.Wait(Ct);
        };
        var saved = false;
        db.SavedChanges += (_, _) => saved = true;

        var running = scene.Transactions.RunBoundAsync(db, async (bound, ct) =>
        {
            ct.Register(cancelled.SetResult);
            await bound.Store.SetAsync(Global, "global", Json("a"), cancellationToken: Ct);
            return true;
        }, Ct);
        await inCall.Task.WaitAsync(Ct);
        scene.Clock.Advance(Limit);
        await cancelled.Task.WaitAsync(Ct);
        var (endedEarly, savedEarly) = (running.IsCompleted, saved);
        release.Set();
        await Assert.ThrowsAsync<TimeoutException>(() => running.WaitAsync(Ct));

        Assert.Equal((false, false, true), (endedEarly, savedEarly, saved));
        await transaction.RollbackAsync(Ct);
        Assert.Equal([], await scene.StoredAsync());
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task The_callers_cancellation_rolls_back_as_a_cancellation_even_when_the_callback_swallows_it(DatabaseKind kind)
    {
        await using var scene = await StartAsync(kind, postgres);
        using var caller = new CancellationTokenSource();

        var thrown = await Record.ExceptionAsync(() => scene.Transactions.RunAsync(async (bound, ct) =>
        {
            await scene.WriteAllAsync(bound);
            await caller.CancelAsync();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => Task.Delay(Timeout.Infinite, ct));
            return true;
        }, caller.Token));

        Assert.IsAssignableFrom<OperationCanceledException>(thrown);
        Assert.Equal([], await scene.StoredAsync());
    }

    [Fact]
    public async Task An_exception_after_the_time_limit_does_not_become_unobserved()
    {
        await using var scene = await StartAsync(DatabaseKind.Sqlite, postgres);
        var message = "late-" + Guid.NewGuid();
        var seen = false;
        void Unobserved(object? sender, UnobservedTaskExceptionEventArgs e) => seen |= e.Exception.ToString().Contains(message, StringComparison.Ordinal);
        TaskScheduler.UnobservedTaskException += Unobserved;
        try
        {
            var exception = await LateAsync(scene, message);
            Assert.True(await Collectability.IsCollectedAsync(exception, Ct));
        }
        finally
        {
            TaskScheduler.UnobservedTaskException -= Unobserved;
        }

        Assert.False(seen);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static async Task<WeakReference> LateAsync(TransactionScene scene, string message)
    {
        var (entered, release) = (Signal(), Signal());
        var thrown = new TaskCompletionSource<WeakReference>(TaskCreationOptions.RunContinuationsAsynchronously);
        var running = scene.Transactions.RunAsync(async (_, _) =>
        {
            entered.SetResult();
            await release.Task;
            var late = new InvalidDataException(message);
            thrown.SetResult(new WeakReference(late));
            throw late;
        }, Ct);
        await entered.Task.WaitAsync(Ct);
        scene.Clock.Advance(Limit);
        await Assert.ThrowsAsync<TimeoutException>(() => running.WaitAsync(Ct));
        release.SetResult();
        return await thrown.Task.WaitAsync(Ct);
    }

    [Fact]
    public async Task A_transaction_the_callback_broke_without_saying_so_is_no_commit_on_Postgres()
    {
        await using var scene = await StartAsync(DatabaseKind.Postgres, postgres);

        var thrown = await Record.ExceptionAsync(() => scene.Transactions.RunAsync(async (bound, ct) =>
        {
            await scene.WriteAllAsync(bound);
            // Postgres refuses a NUL character in a parameter and aborts the transaction.
            Assert.NotNull(await Record.ExceptionAsync(() => bound.Store.GetAsync(Global, "nul\0", ct)));
            return true;
        }, Ct));

        Assert.Equal("25P02", Assert.IsType<Npgsql.PostgresException>(thrown).SqlState);
        Assert.Equal([], await scene.StoredAsync());
    }
}
