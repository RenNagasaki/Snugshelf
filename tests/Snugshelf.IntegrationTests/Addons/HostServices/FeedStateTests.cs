using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Time.Testing;
using Snugshelf.Addons.Abstractions.Feeds;
using Snugshelf.Addons.Abstractions.Store;
using Snugshelf.Core.Data;
using Snugshelf.Core.Entities;
using Snugshelf.IntegrationTests.Database;
using Snugshelf.IntegrationTests.Metadata;
using Snugshelf.IntegrationTests.Postgres;
using Snugshelf.Server.Addons.Hosting;

namespace Snugshelf.IntegrationTests.Addons.HostServices;

/// <summary>
/// <see cref="IAddonFeedStates"/> of a loaded addon (work package m8-addon-host-services scope 7): set rules, paging, limits,
/// deletes, other addons out of reach, bound to a transaction, and the parallel insert.
/// </summary>
public sealed class FeedStateTests(PostgresFixture postgres)
{
    private static readonly DateTimeOffset T0 = HostServiceCase.Start;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static FeedEntryState Row(Guid user, string externalId, DateTimeOffset at, string addon = HostServiceCase.Id) =>
        new() { UserId = user, SourceKind = addon, ExternalId = externalId, UpdatedAt = at };

    private static async Task SeedAsync(ItemHost host, params FeedEntryState[] rows)
    {
        await using var db = await host.ContextAsync();
        db.FeedEntryStates.AddRange(rows);
        await db.SaveChangesAsync(Ct);
    }

    private static async Task<List<(string, Guid, string)>> RowsAsync(ItemHost host)
    {
        await using var db = await host.ContextAsync();
        var rows = await db.FeedEntryStates.AsNoTracking().ToListAsync(Ct);
        return [.. rows.Select(r => (r.SourceKind, r.UserId, r.ExternalId)).OrderBy(r => r.ExternalId, StringComparer.Ordinal)];
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Set_keeps_the_first_watched_time_and_leaves_values_it_was_not_given(DatabaseKind kind)
    {
        var clock = new FakeTimeProvider(T0);
        await using var host = await HostServiceCase.StartAsync(postgres, kind, clock);
        var states = HostServiceCase.Service<IAddonFeedStates>(host);
        var user = await host.AddUserAsync();

        var created = await states.SetAsync(user, "entry", null, 0, Ct);
        clock.Advance(TimeSpan.FromMinutes(1));
        var watched = await states.SetAsync(user, "entry", true, null, Ct);
        clock.Advance(TimeSpan.FromMinutes(1));
        var again = await states.SetAsync(user, "entry", true, IAddonFeedStates.MaxPositionSeconds, Ct);
        clock.Advance(TimeSpan.FromMinutes(1));
        var moved = await states.SetAsync(user, "entry", null, 42, Ct);
        clock.Advance(TimeSpan.FromMinutes(1));
        var cleared = await states.SetAsync(user, "entry", false, null, Ct);
        var second = await states.SetAsync(user, "second", true, null, Ct);
        var unknown = await states.SetAsync(Guid.CreateVersion7(), "entry", true, null, Ct);

        var first = T0.AddMinutes(1);
        Assert.Equal(new AddonFeedState("entry", null, 0, T0), created);
        Assert.Equal(new AddonFeedState("entry", first, 0, first), watched);
        Assert.Equal(new AddonFeedState("entry", first, 604800, T0.AddMinutes(2)), again);
        Assert.Equal(new AddonFeedState("entry", first, 42, T0.AddMinutes(3)), moved);
        Assert.Equal(new AddonFeedState("entry", null, 42, T0.AddMinutes(4)), cleared);
        Assert.Equal(new AddonFeedState("second", T0.AddMinutes(4), null, T0.AddMinutes(4)), second);
        Assert.Null(unknown);
        Assert.Equal([cleared!, second!], (await states.ListAsync(user, cancellationToken: Ct)).States);
        Assert.Equal([(HostServiceCase.Id, user, "entry"), (HostServiceCase.Id, user, "second")], await RowsAsync(host));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Reads_and_deletes_reach_only_the_states_of_the_addon(DatabaseKind kind)
    {
        await using var host = await HostServiceCase.StartAsync(postgres, kind, new FakeTimeProvider(T0));
        var states = HostServiceCase.Service<IAddonFeedStates>(host);
        var (anna, ben) = (await host.AddUserAsync(), await host.AddUserAsync());
        string[] mine = ["a", "B", "a-1", "_c", "~d"];
        await SeedAsync(host, [.. mine.Select(id => Row(anna, id, T0)), Row(ben, "ben", T0), Row(anna, "foreign", T0, HostServiceCase.Neighbour)]);

        List<string> paged = [];
        List<int> sizes = [];
        string? after = null;
        do
        {
            var page = await states.ListAsync(anna, after, 2, Ct);
            paged.AddRange(page.States.Select(s => s.ExternalId));
            sizes.Add(page.States.Count);
            after = page.NextAfterExternalId;
        }
        while (after is not null);
        var full = await states.ListAsync(anna, null, mine.Length, Ct);
        var given = await states.GetAsync(anna, ["a", "a", "foreign", "ben", "missing", "_c"], Ct);
        var none = await states.GetAsync(anna, [], Ct);
        var deleted = await states.DeleteForUserAsync(anna, Ct);

        Assert.Equal([2, 2, 1], sizes);
        Assert.Equal(mine.Order(StringComparer.Ordinal), paged.Order(StringComparer.Ordinal));
        Assert.Equal((mine.Length, (string?)null), (full.States.Count, full.NextAfterExternalId));
        Assert.Equal(["_c", "a"], given.Select(s => s.ExternalId).Order(StringComparer.Ordinal));
        Assert.Empty(none);
        Assert.Equal(mine.Length, deleted);
        Assert.Equal([(HostServiceCase.Id, ben, "ben"), (HostServiceCase.Neighbour, anna, "foreign")], await RowsAsync(host));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Old_states_go_in_batches_over_all_users_and_the_border_stays(DatabaseKind kind)
    {
        await using var host = await HostServiceCase.StartAsync(postgres, kind, new FakeTimeProvider(T0));
        var states = HostServiceCase.Service<IAddonFeedStates>(host);
        var (anna, ben) = (await host.AddUserAsync(), await host.AddUserAsync());
        await SeedAsync(host, Row(anna, "o1", T0.AddDays(-9)), Row(anna, "o2", T0.AddDays(-8)), Row(ben, "o3", T0.AddTicks(-10)),
            Row(ben, "at", T0), Row(ben, "foreign", T0.AddDays(-9), HostServiceCase.Neighbour));
        // The same moment with an offset: Postgres itself accepts only UTC values.
        var before = T0.ToOffset(TimeSpan.FromHours(2));

        List<int> batches = [];
        for (var i = 0; i < 3; i++)
            batches.Add(await states.DeleteOlderThanAsync(before, 2, Ct));

        Assert.Equal([2, 1, 0], batches);
        Assert.Equal([(HostServiceCase.Id, ben, "at"), (HostServiceCase.Neighbour, ben, "foreign")], await RowsAsync(host));
    }

    [Fact]
    public async Task Values_outside_the_rules_are_refused_and_write_nothing()
    {
        await using var host = await HostServiceCase.StartAsync(postgres, DatabaseKind.Sqlite, new FakeTimeProvider(T0));
        var states = HostServiceCase.Service<IAddonFeedStates>(host);
        var user = await host.AddUserAsync();
        var most = Enumerable.Range(0, IAddonFeedStates.MaxPageSize).Select(i => "e" + i).ToList();

        Assert.Empty(await states.GetAsync(user, most, Ct));
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => states.GetAsync(user, [.. most, "more"], Ct));
        foreach (var id in new[] { "", "a b", "a\n", new string('a', 201) })
        {
            await Assert.ThrowsAsync<ArgumentException>(() => states.GetAsync(user, [id], Ct));
            await Assert.ThrowsAsync<ArgumentException>(() => states.SetAsync(user, id, true, null, Ct));
        }
        await Assert.ThrowsAsync<ArgumentException>(() => states.SetAsync(user, "entry", null, null, Ct));
        foreach (var position in new[] { -1, IAddonFeedStates.MaxPositionSeconds + 1 })
            await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => states.SetAsync(user, "entry", null, position, Ct));
        foreach (var limit in new[] { 0, 501 })
        {
            await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => states.ListAsync(user, null, limit, Ct));
            await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => states.DeleteOlderThanAsync(T0, limit, Ct));
        }
        Assert.Empty(await RowsAsync(host));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Bound_states_follow_the_transaction_and_are_refused_after_the_gate_closed(DatabaseKind kind)
    {
        await using var host = await HostServiceCase.StartAsync(postgres, kind, new FakeTimeProvider(T0));
        var addon = HostServiceCase.Addon(host);
        var user = await host.AddUserAsync();
        await SeedAsync(host, Row(user, "kept", T0));

        foreach (var commit in new[] { false, true })
        {
            await using var db = await host.ContextAsync();
            await using var transaction = await db.Database.BeginTransactionAsync(Ct);
            var gate = new AddonBoundGate();
            var bound = addon.Transactions.Bind(db, gate).FeedStates;
            using (AddonTransactionScope.Enter())
            {
                Assert.Equal(1, await bound.DeleteForUserAsync(user, Ct));
                Assert.Equal(new AddonFeedState("new", T0, null, T0), await bound.SetAsync(user, "new", true, null, Ct));
                Assert.Equal(["new"], (await bound.ListAsync(user, cancellationToken: Ct)).States.Select(s => s.ExternalId));
            }
            await gate.CloseAsync();
            if (commit)
                await transaction.CommitAsync(Ct);
            else
                await transaction.RollbackAsync(Ct);

            await Assert.ThrowsAsync<InvalidOperationException>(() => bound.SetAsync(user, "late", true, null, Ct));
            await Assert.ThrowsAsync<InvalidOperationException>(() => bound.ListAsync(user, cancellationToken: Ct));
            Assert.Equal([(HostServiceCase.Id, user, commit ? "new" : "kept")], await RowsAsync(host));
        }
    }

    // Postgres only: a SQLite transaction locks out every other writer from its begin, so nothing can come between.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_bound_write_that_loses_to_a_parallel_change_leaves_the_transaction_and_the_context_usable(bool userGone)
    {
        await using var host = await HostServiceCase.StartAsync(postgres, DatabaseKind.Postgres, new FakeTimeProvider(T0));
        var addon = HostServiceCase.Addon(host);
        var user = await host.AddUserAsync();
        await using var other = await host.ContextAsync();
        await using var db = await host.ContextAsync();
        await using var transaction = await db.Database.BeginTransactionAsync(Ct);
        var saves = 0;
        db.SavingChanges += (_, _) =>
        {
            if (++saves > 1)
                return;
            if (userGone)
            {
                other.Users.Where(u => u.Id == user).ExecuteDelete();
                return;
            }
            var winner = Row(user, "entry", T0.AddMinutes(-5));
            winner.WatchedAt = T0.AddMinutes(-5);
            other.FeedEntryStates.Add(winner);
            other.SaveChanges();
        };

        var bound = addon.Transactions.Bind(db, new AddonBoundGate());
        var state = await bound.FeedStates.SetAsync(user, "entry", true, 7, Ct);
        var tracked = db.ChangeTracker.Entries().Count();
        var stored = await bound.Store.SetAsync(AddonStoreTarget.Global(), "after", AddonFixtures.Element("written"), cancellationToken: Ct);
        await transaction.CommitAsync(Ct);

        Assert.Equal(userGone ? null : new AddonFeedState("entry", T0.AddMinutes(-5), 7, T0), state);
        Assert.Equal((0, AddonStoreStatus.Ok), (tracked, stored.Status));
        Assert.Equal("written", await HostServiceCase.StoredAsync<string>(host, "after"));
        Assert.Equal(userGone ? [] : [(HostServiceCase.Id, user, "entry")], await RowsAsync(host));
    }
}
