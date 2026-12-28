using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.ChangeTracking;
using Snugshelf.Addons.Abstractions.Events;
using Snugshelf.Addons.Abstractions.Lifecycle;
using Snugshelf.Addons.Abstractions.Store;
using Snugshelf.Core.Entities;
using Snugshelf.Core.Events;
using Snugshelf.Core.Items;
using Snugshelf.Data;
using Snugshelf.Data.Addons;
using Snugshelf.Data.Items;
using Snugshelf.Data.Lifecycle;
using Snugshelf.Data.Users;
using Snugshelf.Server.Addons.Hosting;
using ContractConflict = Snugshelf.Addons.Abstractions.Store.AddonMergeConflict;
using ContractExportPart = Snugshelf.Addons.Abstractions.Store.IAddonExportPart;
using ContractPolicy = Snugshelf.Addons.Abstractions.Store.AddonMergePolicy;
using DataConflict = Snugshelf.Data.Addons.AddonMergeConflict;
using DataExportPart = Snugshelf.Data.Addons.IAddonExportPart;
using DataPolicy = Snugshelf.Data.Addons.AddonMergePolicy;

namespace Snugshelf.Server.Addons.Registries;

// The host lookups of Core and Data over the loaded addons. All read the registry per call, so they are empty before step
// 8a and fixed once the registries are sealed.

/// <summary>Visibility of addon client event types: the type's rule, through the failure wrapper.</summary>
public sealed class AddonClientEventRules(AddonRegistry registry, AddonFailureGuard guard) : IClientEventRuleSource
{
    public bool CanSee(Guid userId, bool isAdmin, IClientEvent clientEvent)
    {
        if (clientEvent is not AddonClientEvent addonEvent || AddonKeys.Split(addonEvent.EventType) is not var (addonId, name)
            || registry.Find(addonId) is not { } addon
            || addon.Contributions.ClientEvents.FirstOrDefault(e => e.Name == name)?.Rule is not { } rule)
            return false;
        return guard.Evaluate(addonId, $"client event rule {name}", () => rule(new AddonSubscriber(userId, isAdmin), addonEvent.Payload));
    }
}

/// <summary>Merge rule per key: the registered policy with the longest matching key prefix, <c>keep-target</c> otherwise.</summary>
public sealed class AddonMergePolicies(AddonRegistry registry) : IAddonMergePolicies
{
    public AddonMergeRule Resolve(string addonId, string key)
    {
        ArgumentNullException.ThrowIfNull(key);
        if (registry.Find(addonId) is not { } addon)
            return AddonMergeRule.KeepTarget;
        var policy = addon.Contributions.MergePolicies.Where(p => key.StartsWith(p.KeyPrefix, StringComparison.Ordinal))
            .OrderByDescending(p => p.KeyPrefix.Length).FirstOrDefault();
        return policy?.Policy switch
        {
            null or ContractPolicy.KeepTarget => AddonMergeRule.KeepTarget,
            ContractPolicy.KeepNewer => new AddonMergeRule(DataPolicy.KeepNewer),
            ContractPolicy.Custom => new AddonMergeRule(DataPolicy.Custom, Custom(addon, policy.Custom!)),
            _ => throw new InvalidOperationException($"Unknown merge policy {policy.Policy} of addon {addonId}."),
        };
    }

    private static AddonCustomMerge Custom(LoadedAddon addon, AddonMergeCallback callback) => async (db, conflict, cancellationToken) =>
    {
        var store = addon.Store.Bind(db);
        var contract = new ContractConflict(
            AddonStore.ToEntry(Target(conflict, conflict.FromItemId), conflict.Source),
            AddonStore.ToEntry(Target(conflict, conflict.IntoItemId), conflict.Target),
            store, addon.Services);
        var value = await callback(contract, cancellationToken).ConfigureAwait(false);
        if (value.ValueKind == JsonValueKind.Undefined)
            throw new InvalidOperationException($"The merge callback of addon {addon.Id} returned no value for key '{conflict.Key}'.");
        return value.GetRawText();
    };

    private static AddonStoreTarget Target(DataConflict conflict, Guid itemId) => conflict.Scope switch
    {
        AddonDataScope.Item => AddonStoreTarget.Item(itemId),
        AddonDataScope.UserItem => AddonStoreTarget.UserItem(conflict.UserId!.Value, itemId),
        _ => throw new InvalidOperationException($"A merge conflict in scope {conflict.Scope} is not item-scoped."),
    };
}

/// <summary>
/// The store callbacks of every loaded addon that registered one, with a store bound to the core transaction, and the
/// callbacks before a user deletion (contract 1.8.0) with the work they leave for after the commit.
/// </summary>
public sealed class AddonLifecycleCallbacks(AddonRegistry registry, AddonFailureGuard guard, TimeProvider time) : IAddonLifecycleCallbacks
{
    public static readonly TimeSpan AfterCommitLimit = TimeSpan.FromSeconds(AddonUserDeleting.MaxAfterCommitSeconds);

    public IReadOnlyList<IAddonLifecycleCallback> Callbacks =>
        [.. registry.Addons.Where(a => a.Contributions.UserDeletingCallbacks.Count + a.Contributions.UserDeletedCallbacks.Count
            + a.Contributions.ItemPurgeCallbacks.Count + a.Contributions.ItemMergeCallbacks.Count > 0).Select(a => new Callback(this, a))];

    private AddonFailureGuard Guard => guard;

    /// <summary>The last action started after the commit of a user deletion (tests wait for it).</summary>
    public Task LastAfterCommit { get; private set; } = Task.CompletedTask;

    private void StartAfterCommit(LoadedAddon addon, AddonAfterCommitAction action)
    {
        // The action is no part of the request: without its context an audit entry has no client address.
        using (ExecutionContext.SuppressFlow())
        {
            LastAfterCommit = Task.Run(() => guard.RunAsync(addon.Id, "work after a user deletion", () => RunAfterCommitAsync(addon, action),
                CancellationToken.None));
        }
    }

    private async Task RunAfterCommitAsync(LoadedAddon addon, AddonAfterCommitAction action)
    {
        using var limit = new CancellationTokenSource(AfterCommitLimit, time);
        // On the pool, so an action that blocks before its first await cannot outlast the limit either.
        var running = Task.Run(async () =>
        {
            await using var scope = addon.Services.CreateAsyncScope();
            await action(scope.ServiceProvider, limit.Token).ConfigureAwait(false);
        }, CancellationToken.None);
        try
        {
            await running.WaitAsync(limit.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (limit.IsCancellationRequested)
        {
            // Observes the late exception of an action that ignored its token.
            _ = running.ContinueWith(t => t.Exception, CancellationToken.None, TaskContinuationOptions.OnlyOnFaulted, TaskScheduler.Default);
            throw new TimeoutException($"The work after a user deletion took longer than {AddonUserDeleting.MaxAfterCommitSeconds} seconds.");
        }
    }

    private sealed class Callback(AddonLifecycleCallbacks owner, LoadedAddon addon) : IAddonLifecycleCallback
    {
        private const string Savepoint = "addon_user_deleting";

        public string AddonId => addon.Id;

        public async Task OnUserDeletingAsync(SnugshelfDbContext db, UserDeletionContext context, CancellationToken cancellationToken)
        {
            ArgumentNullException.ThrowIfNull(db);
            ArgumentNullException.ThrowIfNull(context);
            var transaction = db.Database.CurrentTransaction
                ?? throw new InvalidOperationException("User deletion steps run inside the caller's transaction.");
            foreach (var callback in addon.Contributions.UserDeletingCallbacks)
            {
                // Changes of earlier steps belong before the savepoint, otherwise a rollback to it loses them.
                await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
                await transaction.CreateSavepointAsync(Savepoint, cancellationToken).ConfigureAwait(false);
                using var touched = new TouchedEntities(db.ChangeTracker);
                AddonAfterCommitAction? action = null;
                var failure = await owner.Guard.RunInTransactionAsync(addon.Id, "the callback before a user deletion", async () =>
                {
                    action = await addon.Transactions.RunBoundAsync(db, async (bound, token) =>
                    {
                        await using var scope = addon.Services.CreateAsyncScope();
                        return await callback(new AddonUserDeleting(context.UserId, bound.Store, bound.Secrets, scope.ServiceProvider), token)
                            .ConfigureAwait(false);
                    }, cancellationToken).ConfigureAwait(false);
                    // Fails on Postgres when the callback hid a failed statement, which aborted the transaction.
                    await transaction.ReleaseSavepointAsync(Savepoint, cancellationToken).ConfigureAwait(false);
                }, cancellationToken).ConfigureAwait(false);
                if (failure is not null)
                {
                    await transaction.RollbackToSavepointAsync(Savepoint, cancellationToken).ConfigureAwait(false);
                    touched.Detach();
                    context.AfterCommit.Add(failure);
                }
                else if (action is { } work)
                {
                    context.AfterCommit.Add(new AfterCommit(() => owner.StartAfterCommit(addon, work)));
                }
            }
        }

        public async Task OnItemsPurgedAsync(SnugshelfDbContext db, PurgeBatch batch, CancellationToken cancellationToken)
        {
            ArgumentNullException.ThrowIfNull(batch);
            var purge = new AddonItemPurge(batch.ItemIds, batch.LibraryId, addon.Store.Bind(db), addon.Services);
            foreach (var callback in addon.Contributions.ItemPurgeCallbacks)
                await callback(purge, cancellationToken).ConfigureAwait(false);
        }

        public async Task OnItemsMergedAsync(SnugshelfDbContext db, ItemMerge merge, CancellationToken cancellationToken)
        {
            ArgumentNullException.ThrowIfNull(merge);
            var store = addon.Store.Bind(db);
            foreach (var pair in merge.Pairs)
            {
                var itemMerge = new AddonItemMerge(pair.FromItemId, pair.IntoItemId, store, addon.Services);
                foreach (var callback in addon.Contributions.ItemMergeCallbacks)
                    await callback(itemMerge, cancellationToken).ConfigureAwait(false);
            }
        }

        public async Task OnUserDeletedAsync(SnugshelfDbContext db, Guid userId, CancellationToken cancellationToken)
        {
            var deletion = new AddonUserDeletion(userId, addon.Store.Bind(db), addon.Services);
            foreach (var callback in addon.Contributions.UserDeletedCallbacks)
                await callback(deletion, cancellationToken).ConfigureAwait(false);
        }
    }

    /// <summary>What the context started to track or changed since the creation; the core's own entities stay out.</summary>
    private sealed class TouchedEntities : IDisposable
    {
        private readonly ChangeTracker _tracker;
        private readonly HashSet<object> _entities = new(ReferenceEqualityComparer.Instance);

        public TouchedEntities(ChangeTracker tracker)
        {
            _tracker = tracker;
            tracker.Tracked += Add;
            tracker.StateChanged += Add;
        }

        public void Detach()
        {
            _tracker.DetectChanges();
            Dispose();
            foreach (var entity in _entities)
                _tracker.Context.Entry(entity).State = EntityState.Detached;
        }

        public void Dispose()
        {
            _tracker.Tracked -= Add;
            _tracker.StateChanged -= Add;
        }

        private void Add(object? sender, EntityEntryEventArgs e) => _entities.Add(e.Entry.Entity);
    }
}

/// <summary>The addons' own export parts; each writes JSON the host parses into the export.</summary>
public sealed class AddonExportParts(AddonRegistry registry) : IAddonExportParts
{
    public IReadOnlyList<DataExportPart> Parts =>
        [.. registry.Addons.SelectMany(a => a.Named.ExportParts.Select(p => new Part(a, p.Name, p.Type)))];

    private sealed class Part(LoadedAddon addon, string name, Type type) : DataExportPart
    {
        public string AddonId => addon.Id;

        public string Name => name;

        public async Task<JsonNode?> ExportAsync(Guid userId, CancellationToken cancellationToken)
        {
            await using var scope = addon.Services.CreateAsyncScope();
            var part = (ContractExportPart)scope.ServiceProvider.GetRequiredService(type);
            using var buffer = new MemoryStream();
            await using (var writer = new Utf8JsonWriter(buffer))
                await part.WriteAsync(userId, writer, cancellationToken).ConfigureAwait(false);
            return buffer.Length == 0 ? null : JsonNode.Parse(buffer.ToArray());
        }
    }
}

/// <summary>Restore follow-up steps of the loaded addons for start step 9, named <c>&lt;addonId&gt;:&lt;name&gt;</c> in the audit.</summary>
public sealed class AddonRestoreSteps(AddonRegistry registry) : IAddonRestoreStepSource
{
    public IReadOnlyCollection<string> LoadedAddonIds => [.. registry.Addons.Select(a => a.Id)];

    public IReadOnlyList<IRestoreFollowUpStep> Steps => [.. registry.Addons.SelectMany(For)];

    /// <summary>The steps of one addon in name order; also run by the loader for a pending addon.</summary>
    public static IEnumerable<IRestoreFollowUpStep> For(LoadedAddon addon)
    {
        ArgumentNullException.ThrowIfNull(addon);
        return addon.Named.RestoreFollowUpSteps.OrderBy(s => s.Name, StringComparer.Ordinal).Select(s => new Step(addon, s.Name, s.Type));
    }

    private sealed class Step(LoadedAddon addon, string name, Type type) : IRestoreFollowUpStep
    {
        public string Name => addon.Prefixed(name);

        public int Order => 0;

        public Task<RestoreFollowUpStepResult> RunAsync(SnugshelfDbContext db, RestoreFollowUpContext context, CancellationToken cancellationToken)
        {
            ArgumentNullException.ThrowIfNull(context);
            return AddonFailureException.GuardAsync(addon.Id, async () =>
            {
                await using var scope = addon.Services.CreateAsyncScope();
                var step = (IAddonRestoreFollowUpStep)scope.ServiceProvider.GetRequiredService(type);
                var affected = await step.RunAsync(new AddonRestoreContext(context.ArchivedAt, context.KeepLogins, context.Now, addon.Store.Bind(db)),
                    cancellationToken).ConfigureAwait(false);
                return new RestoreFollowUpStepResult(affected);
            }, cancellationToken);
        }
    }
}
