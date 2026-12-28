using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Snugshelf.Addons.Abstractions.Store;
using Snugshelf.Core.Data;
using Snugshelf.Core.Entities;
using Snugshelf.Data;
using Snugshelf.Data.Addons;
using Snugshelf.IntegrationTests.Database;
using Snugshelf.IntegrationTests.Postgres;
using static Snugshelf.IntegrationTests.Addons.Transactions.TransactionScene;
using AddonStoreStatus = Snugshelf.Addons.Abstractions.Store.AddonStoreStatus;

namespace Snugshelf.IntegrationTests.Addons.Transactions;

/// <summary>
/// A refused insert of a bound service (unique key, foreign key, cancellation) leaves the transaction usable and nothing in
/// the change tracker of the shared context. On Postgres the other writer is a second connection; SQLite has one
/// writer, so there the same transaction makes the row. Both providers.
/// </summary>
public sealed class BoundConflictTests(PostgresFixture postgres)
{
    private const string Full = "org.example.full";

    private const string SecretKey = AddonSecretStore.KeyPrefix + "token";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static void BeforeFirstSave(SnugshelfDbContext db, Action act)
    {
        var done = false;
        db.SavingChanges += (_, _) =>
        {
            if (done)
                return;
            done = true;
            act();
        };
    }

    private static void InsertFirst(TransactionScene scene, DatabaseKind kind, SnugshelfDbContext db, string key, Guid? userId)
    {
        if (kind == DatabaseKind.Sqlite)
        {
            db.AddonData.Where(d => d.AddonId == Full && d.Key == "spare" && d.UserId == userId).ExecuteUpdate(u => u.SetProperty(d => d.Key, key));
            return;
        }
        using var other = scene.Host.Host.Services.GetRequiredService<IDbContextFactory<SnugshelfDbContext>>().CreateDbContext();
        other.AddonData.Add(AddonData.Create(Full, userId is null ? AddonDataScope.Global : AddonDataScope.User, key, "\"first\"", scene.Clock.GetUtcNow(), userId: userId));
        other.SaveChanges();
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public Task A_conflicting_global_secret_is_overwritten_and_a_store_write_and_the_commit_follow(DatabaseKind kind) => SecretConflictAsync(kind, perUser: false);

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public Task A_conflicting_user_secret_is_overwritten_and_a_store_write_and_the_commit_follow(DatabaseKind kind) => SecretConflictAsync(kind, perUser: true);

    private async Task SecretConflictAsync(DatabaseKind kind, bool perUser)
    {
        await using var scene = await StartAsync(kind, postgres);
        Guid? owner = perUser ? scene.UserId : null;
        await scene.Store.SetAsync(perUser ? AddonStoreTarget.User(scene.UserId) : Global, "spare", Json("spare"), cancellationToken: Ct);
        await using var db = await scene.Host.ContextAsync();
        await using var transaction = await db.Database.BeginTransactionAsync(Ct);
        BeforeFirstSave(db, () => InsertFirst(scene, kind, db, SecretKey, owner));

        var written = await scene.Transactions.RunBoundAsync(db, async (bound, ct) =>
        {
            if (perUser)
                Assert.True(await bound.Secrets.SetForUserAsync(scene.UserId, "token", "mine", ct));
            else
                await bound.Secrets.SetAsync("token", "mine", ct);
            return (await bound.Store.SetAsync(Global, "after", Json("x"), cancellationToken: ct)).Status;
        }, Ct);
        var tracked = db.ChangeTracker.Entries().Count();
        await transaction.CommitAsync(Ct);

        Assert.Equal((AddonStoreStatus.Ok, 0), (written, tracked));
        Assert.Equal("mine", perUser ? await scene.Secrets.GetForUserAsync(scene.UserId, "token", Ct) : await scene.Secrets.GetAsync("token", Ct));
        Assert.Equal("x", (await scene.Store.GetAsync(Global, "after", Ct))!.Value.GetString());
        await using var check = await scene.Host.ContextAsync();
        Assert.Equal(1, await check.AddonData.CountAsync(d => d.AddonId == Full && d.Key == SecretKey, Ct));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task A_conflicting_store_key_is_a_conflict_and_the_next_write_commits(DatabaseKind kind)
    {
        await using var scene = await StartAsync(kind, postgres);
        await scene.Store.SetAsync(Global, "spare", Json("spare"), cancellationToken: Ct);
        await using var db = await scene.Host.ContextAsync();
        await using var transaction = await db.Database.BeginTransactionAsync(Ct);
        BeforeFirstSave(db, () => InsertFirst(scene, kind, db, "taken", null));

        var statuses = await scene.Transactions.RunBoundAsync(db, async (bound, ct) => (
            (await bound.Store.SetAsync(Global, "taken", Json("mine"), cancellationToken: ct)).Status,
            (await bound.Store.SetAsync(Global, "after", Json("x"), cancellationToken: ct)).Status), Ct);
        var tracked = db.ChangeTracker.Entries().Count();
        await transaction.CommitAsync(Ct);

        Assert.Equal((AddonStoreStatus.Conflict, AddonStoreStatus.Ok), statuses);
        Assert.Equal(0, tracked);
        Assert.Equal(kind == DatabaseKind.Sqlite ? "spare" : "first", (await scene.Store.GetAsync(Global, "taken", Ct))!.Value.GetString());
        Assert.Equal("x", (await scene.Store.GetAsync(Global, "after", Ct))!.Value.GetString());
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task A_secret_of_a_user_gone_meanwhile_and_an_audit_entry_of_an_unknown_user_leave_the_transaction_usable(DatabaseKind kind)
    {
        await using var scene = await StartAsync(kind, postgres);
        await using var db = await scene.Host.ContextAsync();
        await using var transaction = await db.Database.BeginTransactionAsync(Ct);
        BeforeFirstSave(db, () => db.Users.Where(u => u.Id == scene.UserId).ExecuteDelete());

        var (secret, unknown, audit, written) = await scene.Transactions.RunBoundAsync(db, async (bound, ct) => (
            await bound.Secrets.SetForUserAsync(scene.UserId, "token", "mine", ct),
            await bound.Secrets.SetForUserAsync(Guid.CreateVersion7(), "token", "mine", ct),
            await Record.ExceptionAsync(() => bound.Audit.WriteAsync("checked", userId: Guid.CreateVersion7(), cancellationToken: ct)),
            (await bound.Store.SetAsync(Global, "after", Json("x"), cancellationToken: ct)).Status), Ct);
        var tracked = db.ChangeTracker.Entries().Count();
        await transaction.CommitAsync(Ct);

        Assert.Equal((false, false, AddonStoreStatus.Ok, 0), (secret, unknown, written, tracked));
        Assert.IsType<DbUpdateException>(audit);
        await using var check = await scene.Host.ContextAsync();
        Assert.False(await check.AddonData.AnyAsync(d => d.Key == SecretKey, Ct));
        Assert.Equal("x", (await scene.Store.GetAsync(Global, "after", Ct))!.Value.GetString());
    }

    [Fact]
    public async Task A_cancelled_write_does_not_go_in_with_the_next_one()
    {
        await using var scene = await StartAsync(DatabaseKind.Sqlite, postgres);
        await using var db = await scene.Host.ContextAsync();
        await using var transaction = await db.Database.BeginTransactionAsync(Ct);
        CancellationTokenSource? own = null;
        db.SavingChanges += (_, _) => own?.Cancel();

        var cancelled = await scene.Transactions.RunBoundAsync(db, async (bound, ct) =>
        {
            List<bool> outcomes =
            [
                await CancelledAsync(token => bound.Store.SetAsync(Global, "global", Json("x"), cancellationToken: token)),
                await CancelledAsync(token => bound.Secrets.SetAsync("app", "app-secret", token)),
                await CancelledAsync(token => bound.Audit.WriteAsync("checked", userId: scene.UserId, cancellationToken: token)),
            ];
            await bound.Store.SetAsync(Global, "after", Json("x"), cancellationToken: ct);
            return outcomes;
        }, Ct);
        await transaction.CommitAsync(Ct);

        Assert.Equal([true, true, true], cancelled);
        Assert.Equal([], await scene.StoredAsync());
        Assert.Equal("x", (await scene.Store.GetAsync(Global, "after", Ct))!.Value.GetString());

        async Task<bool> CancelledAsync(Func<CancellationToken, Task> write)
        {
            using var source = own = new CancellationTokenSource();
            var thrown = await Record.ExceptionAsync(() => write(source.Token));
            own = null;
            return thrown is OperationCanceledException;
        }
    }
}
