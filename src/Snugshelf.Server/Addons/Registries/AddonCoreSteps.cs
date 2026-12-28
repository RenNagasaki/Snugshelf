using Microsoft.EntityFrameworkCore;
using Snugshelf.Addons.Abstractions.Items;
using Snugshelf.Addons.Abstractions.Lifecycle;
using Snugshelf.Core.Items;
using Snugshelf.Data;
using Snugshelf.Data.Home;
using Snugshelf.Data.Items;
using Snugshelf.Data.Lifecycle;
using Snugshelf.Server.Addons.Hosting;

namespace Snugshelf.Server.Addons.Registries;

// The core reads its steps and hubs from DI once, before step 8a loads any addon; one host step per extension point
// therefore runs the steps of the addons the registry holds at call time.

/// <summary>Start-up steps of the addons in slot <see cref="StartupSlots.Addons"/>, in the order of <see cref="AddonRegistry.Addons"/>, then by step name.</summary>
public sealed class AddonStartupSteps(AddonRegistry registry, AddonFailureGuard guard) : IStartupStep
{
    public int Slot => StartupSlots.Addons;

    public string Name => "addons";

    public async Task RunAsync(CancellationToken cancellationToken)
    {
        foreach (var addon in registry.Addons)
        {
            foreach (var (name, type) in addon.Named.StartupSteps.OrderBy(s => s.Name, StringComparer.Ordinal))
            {
                await guard.RunAsync(addon.Id, $"start-up step {name}", async () =>
                {
                    await using var scope = addon.Services.CreateAsyncScope();
                    await ((IAddonStartupStep)scope.ServiceProvider.GetRequiredService(type)).RunAsync(cancellationToken).ConfigureAwait(false);
                }, cancellationToken).ConfigureAwait(false);
            }
        }
    }
}

/// <summary>
/// Housekeeping steps of the addons as one step <c>addons</c> after the core steps. Every call runs one batch of one addon
/// step inside a savepoint of the host's transaction: a failing step is rolled back to the savepoint, reported (the notice
/// after the commit) and skipped, and the run fails at its end like a failing core step.
/// </summary>
public sealed class AddonHousekeepingSteps(AddonRegistry registry, AddonFailureGuard guard) : IHousekeepingStep
{
    private const string Savepoint = "addon_housekeeping";

    private readonly Lock _gate = new();
    private HousekeepingContext? _run;
    private int _index;
    private List<string> _failed = [];

    public string Name => "addons";

    public int Order => 1000;

    public async Task<HousekeepingStepResult> RunAsync(SnugshelfDbContext db, HousekeepingContext context, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(db);
        ArgumentNullException.ThrowIfNull(context);
        var steps = registry.Addons.SelectMany(a => a.Named.HousekeepingSteps.OrderBy(s => s.Name, StringComparer.Ordinal).Select(s => (Addon: a, s.Name, s.Type)))
            .ToList();
        int index;
        lock (_gate)
        {
            if (!ReferenceEquals(_run, context))
            {
                _run = context;
                _index = 0;
                _failed = [];
            }
            index = _index;
        }
        if (index >= steps.Count)
            return Finish();

        var (addon, name, type) = steps[index];
        var transaction = db.Database.CurrentTransaction
            ?? throw new InvalidOperationException("Housekeeping steps run inside the host's transaction.");
        await transaction.CreateSavepointAsync(Savepoint, cancellationToken).ConfigureAwait(false);
        AddonHousekeepingResult? result = null;
        var failure = await guard.RunInTransactionAsync(addon.Id, $"housekeeping step {name}", async () =>
        {
            await using var scope = addon.Services.CreateAsyncScope();
            var step = (IAddonHousekeepingStep)scope.ServiceProvider.GetRequiredService(type);
            var gate = new AddonBoundGate();
            var bound = addon.Transactions.Bind(db, gate);
            try
            {
                result = await step.RunAsync(new AddonHousekeepingContext(context.Now, bound.Store)
                {
                    FeedStates = bound.FeedStates,
                    Notifications = bound.Notifications,
                }, cancellationToken).ConfigureAwait(false);
            }
            finally
            {
                await gate.CloseAsync().ConfigureAwait(false);
            }
        }, cancellationToken).ConfigureAwait(false);
        var ok = failure is null;
        if (!ok)
        {
            await transaction.RollbackToSavepointAsync(Savepoint, cancellationToken).ConfigureAwait(false);
            db.ChangeTracker.Clear();
        }
        else
        {
            await transaction.ReleaseSavepointAsync(Savepoint, cancellationToken).ConfigureAwait(false);
        }
        lock (_gate)
        {
            if (!ok)
                _failed.Add(addon.Prefixed(name));
            if (!ok || result is not { More: true })
                _index++;
            return new HousekeepingStepResult(result?.Deleted ?? 0, More: true, AfterCommit: failure);
        }
    }

    private HousekeepingStepResult Finish()
    {
        List<string> failed;
        lock (_gate)
        {
            failed = _failed;
            _run = null;
        }
        if (failed.Count > 0)
            throw new InvalidOperationException($"Addon housekeeping steps failed: {string.Join(", ", failed)}.");
        return new HousekeepingStepResult(0);
    }
}

/// <summary>
/// Home hubs of the addons (order 100..199 among themselves, equal orders in the order of
/// <see cref="AddonRegistry.Addons"/>, then by name): the addon's ids, limited to the library of the request,
/// visible to the viewer, trimmed to the hub limit, with the title in the request language.
/// </summary>
public sealed class AddonHomeHubs(AddonRegistry registry, AddonFailureGuard guard) : IHomeHub
{
    public int Order => 100;

    public async Task<IReadOnlyList<HomeHubResult>> GetAsync(SnugshelfDbContext db, ItemViewer viewer, HomeContext context, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(db);
        ArgumentNullException.ThrowIfNull(viewer);
        ArgumentNullException.ThrowIfNull(context);
        var hubs = registry.Addons.SelectMany(a => a.Contributions.Hubs.OrderBy(h => h.Name, StringComparer.Ordinal).Select(h => (Addon: a, Hub: h)))
            .OrderBy(h => h.Hub.Order);
        var results = new List<HomeHubResult>();
        foreach (var (addon, hub) in hubs)
        {
            IReadOnlyList<Guid> ids = [];
            var ok = await guard.RunAsync(addon.Id, $"home hub {hub.Name}", async () =>
            {
                await using var scope = addon.Services.CreateAsyncScope();
                var instance = (IAddonHomeHub)scope.ServiceProvider.GetRequiredService(hub.HubType);
                ids = await instance.GetAsync(new AddonViewer(viewer.UserId, viewer.IsAdmin), scope.ServiceProvider.GetRequiredService<IItemQuery>(),
                    cancellationToken).ConfigureAwait(false) ?? [];
            }, cancellationToken).ConfigureAwait(false);
            if (!ok)
                continue;
            var distinct = ids.Distinct().ToList();
            if (distinct.Count > 0)
            {
                // Filtered before trimming, so hidden items never push visible ones out of the limit.
                var visible = (await context.InLibrary(db.VisibleItemsFor(viewer)).Where(i => distinct.Contains(i.Id)).Select(i => i.Id)
                    .ToListAsync(cancellationToken).ConfigureAwait(false)).ToHashSet();
                distinct = [.. distinct.Where(visible.Contains)];
            }
            results.Add(new HomeHubResult(addon.Prefixed(hub.Name), null, [.. distinct.Take(context.Limit)], Title: Title(hub, context.Language)));
        }
        return results;
    }

    public static string Title(AddonHubRegistration hub, string language)
    {
        ArgumentNullException.ThrowIfNull(hub);
        return hub.Titles.TryGetValue(language, out var title) && !string.IsNullOrWhiteSpace(title) ? title : hub.Titles["en"];
    }
}
