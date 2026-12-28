using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Time.Testing;
using Snugshelf.Addons.Abstractions.Notifications;
using Snugshelf.Core.Data;
using Snugshelf.Core.Entities;
using Snugshelf.Core.Events;
using Snugshelf.Core.Notifications;
using Snugshelf.IntegrationTests.Database;
using Snugshelf.IntegrationTests.Metadata;
using Snugshelf.IntegrationTests.Postgres;
using Snugshelf.Server.Addons.Hosting;

namespace Snugshelf.IntegrationTests.Addons.HostServices;

/// <summary>
/// Listing and deleting the addon's own notifications (work package m8-addon-host-services scope 8): rows the user removed
/// included, core kinds and other addons out of reach, no client event, bound to a transaction. Both providers.
/// </summary>
public sealed class OwnNotificationTests(PostgresFixture postgres)
{
    private const string Kind = HostServiceCaseAddon.Kind;
    private const string FullKind = HostServiceCase.Id + ":" + Kind;
    private const string SpareKind = HostServiceCase.Id + ":" + HostServiceCaseAddon.SpareKind;
    private const string ForeignKind = HostServiceCase.Neighbour + ":" + Kind;

    private static readonly DateTimeOffset T0 = HostServiceCase.Start;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static UserNotification Row(Guid user, string dedupeKey, string kind = FullKind, bool removed = false) =>
        new() { UserId = user, Kind = kind, DedupeKey = dedupeKey, CreatedAt = T0, DeletedAt = removed ? T0 : null };

    private static async Task SeedAsync(ItemHost host, params UserNotification[] rows)
    {
        await using var db = await host.ContextAsync();
        db.UserNotifications.AddRange(rows);
        await db.SaveChangesAsync(Ct);
    }

    private static async Task<List<string>> LeftAsync(ItemHost host)
    {
        await using var db = await host.ContextAsync();
        return [.. (await db.UserNotifications.AsNoTracking().Select(n => n.DedupeKey).ToListAsync(Ct)).Order(StringComparer.Ordinal)];
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task List_pages_every_row_of_the_kind_once_and_nothing_else(DatabaseKind kind)
    {
        await using var host = await HostServiceCase.StartAsync(postgres, kind, new FakeTimeProvider(T0));
        var notifications = HostServiceCase.Service<IAddonNotifications>(host);
        var (anna, ben) = (await host.AddUserAsync(), await host.AddUserAsync());
        UserNotification[] mine = [Row(anna, "1"), Row(ben, "1"), Row(anna, "2", removed: true), Row(anna, "3"), Row(ben, "4")];
        await SeedAsync(host, [.. mine, Row(anna, "spare", SpareKind), Row(anna, "core", NotificationKinds.FeedEntry), Row(anna, "foreign", ForeignKind)]);

        List<AddonNotificationEntry> listed = [];
        List<int> sizes = [];
        Guid? after = null;
        do
        {
            var page = await notifications.ListAsync(Kind, after, 2, Ct);
            listed.AddRange(page.Entries);
            sizes.Add(page.Entries.Count);
            after = page.NextAfterId;
        }
        while (after is not null);

        Assert.Equal([2, 2, 1], sizes);
        Assert.Equal(mine.Select(n => new AddonNotificationEntry(n.Id, n.UserId, n.DedupeKey, T0)).OrderBy(n => n.Id), listed);
        Assert.Null((await notifications.ListAsync(Kind, null, mine.Length, Ct)).NextAfterId);
        await Assert.ThrowsAsync<ArgumentException>(() => notifications.ListAsync("feed-entry", cancellationToken: Ct));
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => notifications.ListAsync(Kind, null, 0, Ct));
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => notifications.ListAsync(Kind, null, 501, Ct));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Deletes_remove_own_rows_without_an_event_and_free_the_dedupe_key(DatabaseKind kind)
    {
        await using var host = await HostServiceCase.StartAsync(postgres, kind, new FakeTimeProvider(T0));
        var notifications = HostServiceCase.Service<IAddonNotifications>(host);
        var (anna, ben) = (await host.AddUserAsync(), await host.AddUserAsync());
        var gone = Row(anna, "gone", removed: true);
        var core = Row(anna, "core", NotificationKinds.FeedEntry);
        var foreign = Row(anna, "foreign", ForeignKind);
        await SeedAsync(host, gone, core, foreign, Row(anna, "a1"), Row(anna, "a2", removed: true), Row(ben, "b1"), Row(anna, "spare", SpareKind));
        List<Guid> notified = [];
        using var subscription = host.Host.Services.GetRequiredService<IEventBus>().Subscribe<IClientEvent>(e =>
        {
            if (e is NotificationClientEvent changed)
                notified.Add(changed.UserId);
        });
        var draft = new AddonNotificationDraft(anna, Kind, "gone");

        var publishedOverTombstone = await notifications.PublishAsync(draft, Ct);
        var byId = await notifications.DeleteAsync([gone.Id, gone.Id, core.Id, foreign.Id, Guid.CreateVersion7()], Ct);
        var afterIds = await LeftAsync(host);
        var byUser = await notifications.DeleteForUserAsync(anna, Kind, Ct);
        var eventsOfDeletes = notified.Count;
        var publishedAgain = await notifications.PublishAsync(draft, Ct);

        Assert.Equal((false, 1, 2, 0, true), (publishedOverTombstone, byId, byUser, eventsOfDeletes, publishedAgain));
        Assert.Equal(["a1", "a2", "b1", "core", "foreign", "spare"], afterIds);
        Assert.Equal(["b1", "core", "foreign", "gone", "spare"], await LeftAsync(host));
        Assert.Equal([anna], notified);
        await Assert.ThrowsAsync<ArgumentException>(() => notifications.DeleteForUserAsync(anna, "feed-entry", Ct));
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(
            () => notifications.DeleteAsync([.. Enumerable.Range(0, 501).Select(_ => Guid.CreateVersion7())], Ct));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Bound_deletes_follow_the_transaction_and_are_refused_after_the_gate_closed(DatabaseKind kind)
    {
        await using var host = await HostServiceCase.StartAsync(postgres, kind, new FakeTimeProvider(T0));
        var addon = HostServiceCase.Addon(host);
        var user = await host.AddUserAsync();
        var row = Row(user, "one");
        await SeedAsync(host, row, Row(user, "two"));

        foreach (var commit in new[] { false, true })
        {
            await using var db = await host.ContextAsync();
            await using var transaction = await db.Database.BeginTransactionAsync(Ct);
            var gate = new AddonBoundGate();
            var bound = addon.Transactions.Bind(db, gate).Notifications;
            using (AddonTransactionScope.Enter())
            {
                Assert.Equal(1, await bound.DeleteAsync([row.Id], Ct));
                Assert.Equal(["two"], (await bound.ListAsync(Kind, cancellationToken: Ct)).Entries.Select(n => n.DedupeKey));
                Assert.Equal(1, await bound.DeleteForUserAsync(user, Kind, Ct));
            }
            await gate.CloseAsync();
            if (commit)
                await transaction.CommitAsync(Ct);
            else
                await transaction.RollbackAsync(Ct);

            await Assert.ThrowsAsync<InvalidOperationException>(() => bound.ListAsync(Kind, cancellationToken: Ct));
            await Assert.ThrowsAsync<InvalidOperationException>(() => bound.DeleteForUserAsync(user, Kind, Ct));
            Assert.Equal(commit ? [] : ["one", "two"], await LeftAsync(host));
        }
    }
}
