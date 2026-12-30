using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Snugshelf.Addons.Abstractions;
using Snugshelf.Addons.Abstractions.Feeds;
using Snugshelf.Addons.Abstractions.Jobs;
using Snugshelf.Addons.Abstractions.Notifications;
using Snugshelf.Addons.Abstractions.Security;
using Snugshelf.Addons.Abstractions.Services;
using Snugshelf.Addons.Abstractions.Store;
using Snugshelf.Core.Data;
using Snugshelf.IntegrationTests.Database;
using Snugshelf.IntegrationTests.Metadata;
using Snugshelf.IntegrationTests.Postgres;
using Snugshelf.Server.Addons.Hosting;
using Snugshelf.Server.Addons.Registries;

namespace Snugshelf.IntegrationTests.Addons.HostWiring;

/// <summary>
/// The host services of a loaded addon inside and outside a transaction (work package m8-addon-host-services scope 4):
/// every unbound write is refused inside <see cref="AddonTransactionScope"/>, the services of
/// <see cref="AddonTransactions.Bind"/> work on the given transaction until their gate closes. Both providers.
/// </summary>
public sealed class HostWiringTests(PostgresFixture postgres)
{
    private static readonly AddonStoreTarget Global = AddonStoreTarget.Global();

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static LoadedAddon Addon(ItemHost host, AddonFixture fixture) => host.Host.Services.GetRequiredService<AddonRegistry>().Find(fixture.Id)!;

    private static JsonElement Json(string value) => JsonSerializer.SerializeToElement(value);

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Every_unbound_write_is_refused_inside_a_scope_and_works_after_it(DatabaseKind kind)
    {
        await using var host = await AddonFixtures.StartWithAsync(kind, postgres, AddonFixture.Full);
        var services = Addon(host, AddonFixture.Full).Services;
        var store = services.GetRequiredService<IAddonStore>();
        var secrets = services.GetRequiredService<IAddonSecrets>();
        var feeds = services.GetRequiredService<IAddonFeedStates>();
        var notifications = services.GetRequiredService<IAddonNotifications>();
        var jobs = services.GetRequiredService<IAddonJobScheduler>();
        var rows = services.GetRequiredService<IAddonServices>();
        var user = host.AdminId;
        var id = Guid.CreateVersion7();
        var service = new ServiceInput("bookshop", "Shop", "http://shop.example.org", "{}");
        var audit = new ServiceSecretAudit("checked", user);
        var target = new ServiceTargetInput(ServiceRules.Movie, "Target", ServiceRules.Standard, false, "{}");
        await secrets.SetAsync("kept", "value", Ct);
        List<(string Name, Func<Task> Write)> writes =
        [
            ("store set", () => store.SetAsync(Global, "wiring", Json("scoped"), cancellationToken: Ct)),
            ("store delete", () => store.DeleteAsync(Global, "wiring", cancellationToken: Ct)),
            ("secret set", () => secrets.SetAsync("wiring", "scoped", Ct)),
            ("secret delete", () => secrets.DeleteAsync("kept", Ct)),
            ("user secret set", () => secrets.SetForUserAsync(user, "wiring", "scoped", Ct)),
            ("user secret delete", () => secrets.DeleteForUserAsync(user, "wiring", Ct)),
            ("audit", () => services.GetRequiredService<IAddonAudit>().WriteAsync("checked", cancellationToken: Ct)),
            ("feed state set", () => feeds.SetAsync(user, "entry", true, null, Ct)),
            ("feed states of a user", () => feeds.DeleteForUserAsync(user, Ct)),
            ("old feed states", () => feeds.DeleteOlderThanAsync(DateTimeOffset.UnixEpoch, cancellationToken: Ct)),
            ("notification publish", () => notifications.PublishAsync(new AddonNotificationDraft(user, "news", "dedupe"), Ct)),
            ("notification delete", () => notifications.DeleteAsync([id], Ct)),
            ("notifications of a user", () => notifications.DeleteForUserAsync(user, "news", Ct)),
            ("job", () => jobs.EnqueueAsync("work", cancellationToken: Ct)),
            ("idle job", () => jobs.EnqueueIfIdleAsync("work", Ct)),
            ("notice", () => services.GetRequiredService<IAddonNotices>().RaiseAsync("wiring", cancellationToken: Ct)),
            ("service create", () => rows.CreateAsync(service, Ct)),
            ("audited service create", () => rows.CreateAsync(service, audit, Ct)),
            ("service update", () => rows.UpdateAsync(id, service, 0, Ct)),
            ("service delete", () => rows.DeleteAsync(id, Ct)),
            ("webhook secret", () => rows.IssueWebhookSecretAsync(id, Ct)),
            ("audited webhook secret", () => rows.IssueWebhookSecretAsync(id, audit, Ct)),
            ("target create", () => rows.CreateTargetAsync(id, target, Ct)),
            ("target update", () => rows.UpdateTargetAsync(id, id, target, 0, Ct)),
            ("target delete", () => rows.DeleteTargetAsync(id, id, Ct)),
            ("nested transaction", () => services.GetRequiredService<IAddonTransactions>().RunAsync((_, _) => Task.FromResult(true), Ct)),
        ];

        List<(string Name, Type? Failure)> outcomes = [];
        using (AddonTransactionScope.Enter())
        {
            foreach (var (name, write) in writes)
                outcomes.Add((name, (await Record.ExceptionAsync(write))?.GetType()));
        }
        var stored = await store.GetAsync(Global, "wiring", Ct);
        var written = await store.SetAsync(Global, "wiring", Json("free"), cancellationToken: Ct);

        Assert.Equal(writes.Select(w => (w.Name, (Type?)typeof(InvalidOperationException))), outcomes);
        Assert.Null(stored);
        Assert.Equal((null, "value"), (await secrets.GetAsync("wiring", Ct), await secrets.GetAsync("kept", Ct)));
        Assert.Equal(AddonStoreStatus.Ok, written.Status);
        Assert.Equal("free", (await store.GetAsync(Global, "wiring", Ct))!.Value.GetString());
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task A_bound_store_follows_the_transaction_inside_a_scope_and_is_refused_after_the_gate_closed(DatabaseKind kind)
    {
        await using var host = await AddonFixtures.StartWithAsync(kind, postgres, AddonFixture.Full);
        var addon = Addon(host, AddonFixture.Full);

        var (rolledBack, insideRolledBack) = await WriteAsync("dropped", commit: false);
        var afterRollback = await addon.Store.GetAsync(Global, "dropped", Ct);
        var (committed, insideCommitted) = await WriteAsync("kept", commit: true);
        var afterCommit = await addon.Store.GetAsync(Global, "kept", Ct);

        Assert.Equal(("written", "written"), (insideRolledBack, insideCommitted));
        Assert.Null(afterRollback);
        Assert.Equal("written", afterCommit!.Value.GetString());
        foreach (var bound in new[] { rolledBack, committed })
        {
            await Assert.ThrowsAsync<InvalidOperationException>(() => bound.Store.GetAsync(Global, "kept", Ct));
            await Assert.ThrowsAsync<InvalidOperationException>(() => bound.Store.SetAsync(Global, "late", Json("late"), cancellationToken: Ct));
        }
        Assert.Null(await addon.Store.GetAsync(Global, "late", Ct));

        async Task<(AddonTransaction Bound, string? Read)> WriteAsync(string name, bool commit)
        {
            await using var db = await host.ContextAsync();
            await using var transaction = await db.Database.BeginTransactionAsync(Ct);
            var gate = new AddonBoundGate();
            var bound = addon.Transactions.Bind(db, gate);
            string? read;
            using (AddonTransactionScope.Enter())
            {
                Assert.Equal(AddonStoreStatus.Ok, (await bound.Store.SetAsync(Global, name, Json("written"), cancellationToken: Ct)).Status);
                read = (await bound.Store.GetAsync(Global, name, Ct))!.Value.GetString();
            }
            await gate.CloseAsync();
            if (commit)
                await transaction.CommitAsync(Ct);
            else
                await transaction.RollbackAsync(Ct);
            return (bound, read);
        }
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Bound_notifications_refuse_to_publish_and_the_same_draft_is_created_after_the_commit(DatabaseKind kind)
    {
        await using var host = await AddonFixtures.StartWithAsync(kind, postgres, AddonFixture.Library);
        var addon = Addon(host, AddonFixture.Library);
        var user = await host.AddUserAsync();
        var draft = new AddonNotificationDraft(user, "new-book", "wiring:1");

        await using (var db = await host.ContextAsync())
        {
            await using var transaction = await db.Database.BeginTransactionAsync(Ct);
            var bound = addon.Transactions.Bind(db, new AddonBoundGate());
            await Assert.ThrowsAsync<InvalidOperationException>(() => bound.Notifications.PublishAsync(draft, Ct));
            await transaction.CommitAsync(Ct);
        }
        await using var context = await host.ContextAsync();
        var before = await context.UserNotifications.CountAsync(n => n.UserId == user, Ct);
        var created = await addon.Services.GetRequiredService<IAddonNotifications>().PublishAsync(draft, Ct);

        Assert.Equal((0, true), (before, created));
        Assert.Equal(["org.example.books:new-book"], await context.UserNotifications.Where(n => n.UserId == user).Select(n => n.Kind).ToListAsync(Ct));
    }
}
