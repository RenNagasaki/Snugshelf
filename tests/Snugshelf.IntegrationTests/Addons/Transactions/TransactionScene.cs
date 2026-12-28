using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Time.Testing;
using Snugshelf.Addons.Abstractions;
using Snugshelf.Addons.Abstractions.Feeds;
using Snugshelf.Addons.Abstractions.Notifications;
using Snugshelf.Addons.Abstractions.Security;
using Snugshelf.Addons.Abstractions.Store;
using Snugshelf.Core.Data;
using Snugshelf.Core.Security;
using Snugshelf.Data;
using Snugshelf.IntegrationTests.Metadata;
using Snugshelf.IntegrationTests.Postgres;
using Snugshelf.Server.Addons.Hosting;
using Snugshelf.Server.Addons.Registries;

namespace Snugshelf.IntegrationTests.Addons.Transactions;

/// <summary>
/// A host with the Full fixture, its host services and what a transaction left in the database. Only <see cref="Transactions"/>
/// runs on the fake clock: on a clock of the whole host an advance also fires host timers, whose writes wait for the open
/// transaction on SQLite.
/// </summary>
internal sealed class TransactionScene(ItemHost host, Guid userId) : IAsyncDisposable
{
    /// <summary>What <see cref="StoredAsync"/> answers after a committed <see cref="WriteAllAsync"/>.</summary>
    public static readonly IReadOnlyList<string> Everything = ["global", "mine", "app", "token", "audit"];

    public static readonly AddonStoreTarget Global = AddonStoreTarget.Global();

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public ItemHost Host => host;

    public FakeTimeProvider Clock { get; } = new(SnugshelfDbContext.TruncateToMicroseconds(DateTimeOffset.UtcNow));

    public Guid UserId => userId;

    public LoadedAddon Addon { get; } = host.Host.Services.GetRequiredService<AddonRegistry>().Find(AddonFixture.Full.Id)!;

    public AddonTransactions Transactions => field ??= new AddonTransactions(Addon.Services.GetRequiredService<AddonContext>(),
        host.Host.Services.GetRequiredService<IDbContextFactory<SnugshelfDbContext>>(), Clock, Addon.Store,
        (AddonSecrets)Secrets, (AddonAudit)Addon.Services.GetRequiredService<IAddonAudit>(),
        (AddonFeedStates)Addon.Services.GetRequiredService<IAddonFeedStates>(),
        (AddonNotifications)Addon.Services.GetRequiredService<IAddonNotifications>());

    public IAddonStore Store => Addon.Store;

    public IAddonSecrets Secrets => Addon.Services.GetRequiredService<IAddonSecrets>();

    public static async Task<TransactionScene> StartAsync(DatabaseKind kind, PostgresFixture postgres)
    {
        var host = await AddonFixtures.StartWithAsync(kind, postgres, AddonFixture.Full);
        return new TransactionScene(host, await host.AddUserAsync());
    }

    public static JsonElement Json(string value) => JsonSerializer.SerializeToElement(value);

    public async Task WriteAllAsync(AddonTransaction bound)
    {
        Assert.Equal(AddonStoreStatus.Ok, (await bound.Store.SetAsync(Global, "global", Json("a"), cancellationToken: Ct)).Status);
        Assert.Equal(AddonStoreStatus.Ok, (await bound.Store.SetAsync(AddonStoreTarget.User(userId), "mine", Json("b"), cancellationToken: Ct)).Status);
        await bound.Secrets.SetAsync("app", "app-secret", Ct);
        Assert.True(await bound.Secrets.SetForUserAsync(userId, "token", "user-secret", Ct));
        await bound.Audit.WriteAsync("checked", userId: userId, cancellationToken: Ct);
    }

    /// <summary>Which rows of <see cref="WriteAllAsync"/> are stored, read outside any transaction.</summary>
    public async Task<IReadOnlyList<string>> StoredAsync()
    {
        List<string> stored = [];
        if (await Store.GetAsync(Global, "global", Ct) is not null)
            stored.Add("global");
        if (await Store.GetAsync(AddonStoreTarget.User(userId), "mine", Ct) is not null)
            stored.Add("mine");
        if (await Secrets.GetAsync("app", Ct) == "app-secret")
            stored.Add("app");
        if (await Secrets.GetForUserAsync(userId, "token", Ct) == "user-secret")
            stored.Add("token");
        var kind = SecurityAuditKind.From(AddonFixture.Full.Id + ":checked");
        await using var db = await host.ContextAsync();
        if (await db.SecurityAudits.AnyAsync(a => a.Kind == kind && a.UserId == userId, Ct))
            stored.Add("audit");
        return stored;
    }

    public ValueTask DisposeAsync() => host.DisposeAsync();
}
