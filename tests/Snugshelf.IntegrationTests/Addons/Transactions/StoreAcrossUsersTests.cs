using Snugshelf.Addons.Abstractions.Store;
using Snugshelf.Core.Data;
using Snugshelf.Core.Entities;
using Snugshelf.IntegrationTests.Database;
using Snugshelf.IntegrationTests.Metadata;
using Snugshelf.IntegrationTests.Postgres;
using Snugshelf.LibraryTypes.Video;
using static Snugshelf.IntegrationTests.Addons.Transactions.TransactionScene;

namespace Snugshelf.IntegrationTests.Addons.Transactions;

/// <summary><see cref="IAddonStore.ListUsersAsync"/> (work package m8-addon-host-services scope 6). Both providers.</summary>
public sealed class StoreAcrossUsersTests(PostgresFixture postgres)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Pages_hold_every_user_of_the_key_once_in_id_order_and_nothing_else(DatabaseKind kind)
    {
        await using var scene = await StartAsync(kind, postgres);
        var host = scene.Host;
        var library = await host.CreateLibraryAsync("Films", ItemHost.Movies, host.Folder("films"));
        var item = await host.AddItemAsync(library.Id, VideoKinds.Movie, "One");
        List<Guid> users = [];
        for (var i = 0; i < 5; i++)
            users.Add(await host.AddUserAsync());
        foreach (var user in Enumerable.Reverse(users))
            await scene.Store.SetAsync(AddonStoreTarget.User(user), "account", Json("of " + user), cancellationToken: Ct);
        await scene.Store.SetAsync(AddonStoreTarget.User(scene.UserId), "account2", Json("longer key"), cancellationToken: Ct);
        await scene.Store.SetAsync(AddonStoreTarget.User(scene.UserId), "Account", Json("other case"), cancellationToken: Ct);
        await scene.Store.SetAsync(AddonStoreTarget.UserItem(scene.UserId, item.Id), "account", Json("other scope"), cancellationToken: Ct);
        await scene.Store.SetAsync(Global, "account", Json("global"), cancellationToken: Ct);
        await scene.Secrets.SetForUserAsync(scene.UserId, "account", "secret", Ct);
        await using (var db = await host.ContextAsync())
        {
            db.AddonData.Add(AddonData.Create("org.example.other", AddonDataScope.User, "account", "\"foreign\"", scene.Clock.GetUtcNow(), userId: scene.UserId));
            await db.SaveChangesAsync(Ct);
        }

        List<AddonStoreUserPage> pages = [await scene.Store.ListUsersAsync("account", limit: 2, cancellationToken: Ct)];
        while (pages[^1].NextAfterUserId is { } after)
            pages.Add(await scene.Store.ListUsersAsync("account", after, 2, Ct));
        var exact = await scene.Store.ListUsersAsync("account", limit: 5, cancellationToken: Ct);

        var expected = users.OrderBy(u => u.ToString("N"), StringComparer.Ordinal).ToList();
        Assert.Equal([2, 2, 1], pages.Select(p => p.Entries.Count));
        Assert.Equal(expected.Select(u => (AddonStoreTarget.User(u), "account", (string?)("of " + u))),
            pages.SelectMany(p => p.Entries).Select(e => (e.Target, e.Key, e.Value.GetString())));
        Assert.Equal((5, (Guid?)null), (exact.Entries.Count, exact.NextAfterUserId));
        Assert.Empty((await scene.Store.ListUsersAsync("nobody", cancellationToken: Ct)).Entries);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task A_bound_listing_sees_the_writes_of_its_transaction_and_an_unbound_one_only_after_the_commit(DatabaseKind kind)
    {
        await using var scene = await StartAsync(kind, postgres);
        IReadOnlyList<Guid?> bound = [], unbound = [];

        await scene.Transactions.RunAsync(async (transaction, ct) =>
        {
            await transaction.Store.SetAsync(AddonStoreTarget.User(scene.UserId), "account", Json("x"), cancellationToken: ct);
            bound = await UsersAsync(transaction.Store);
            unbound = await UsersAsync(scene.Store);
            return true;
        }, Ct);

        Assert.Equal([scene.UserId], bound);
        Assert.Empty(unbound);
        Assert.Equal([scene.UserId], await UsersAsync(scene.Store));

        static async Task<IReadOnlyList<Guid?>> UsersAsync(IAddonStore store) =>
            [.. (await store.ListUsersAsync("account", cancellationToken: Ct)).Entries.Select(e => e.Target.UserId)];
    }

    [Fact]
    public async Task Limits_outside_1_to_500_and_reserved_keys_are_refused()
    {
        await using var scene = await StartAsync(DatabaseKind.Sqlite, postgres);
        await scene.Store.SetAsync(AddonStoreTarget.User(scene.UserId), "account", Json("x"), cancellationToken: Ct);

        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => scene.Store.ListUsersAsync("account", limit: 0, cancellationToken: Ct));
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => scene.Store.ListUsersAsync("account", limit: 501, cancellationToken: Ct));
        await Assert.ThrowsAsync<ArgumentException>(() => scene.Store.ListUsersAsync("$secret:token", cancellationToken: Ct));
        Assert.Equal([AddonStoreTarget.User(scene.UserId)], (await scene.Store.ListUsersAsync("account", limit: 500, cancellationToken: Ct)).Entries.Select(e => e.Target));
    }
}
