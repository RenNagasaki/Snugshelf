using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Extensions.DependencyInjection;
using Snugshelf.Addons.Abstractions;
using Snugshelf.Addons.Abstractions.Building;
using Snugshelf.Addons.Abstractions.Jobs;
using Snugshelf.Addons.Abstractions.LibraryTypes;
using Snugshelf.Addons.Abstractions.Lifecycle;
using Snugshelf.Addons.Abstractions.Notifications;
using Snugshelf.Addons.Abstractions.Store;
using Snugshelf.Core.Data;
using Snugshelf.IntegrationTests.Metadata;
using Snugshelf.IntegrationTests.Postgres;
using Snugshelf.Server.Addons.Hosting;
using Snugshelf.Server.Addons.Registries;

namespace Snugshelf.IntegrationTests.Addons.HostServices;

/// <summary>
/// A small addon on contract 1.8.0: library type <c>comics</c>, notification kinds <c>arrived</c> and <c>spare</c>, the job
/// <c>work</c> that waits for the lock <c>hold</c>, three timers that note their run times, and the housekeeping step
/// <c>sweep</c>. The global store rows <c>sweep:*</c> switch the step and carry what it saw.
/// </summary>
public sealed class HostServiceCaseAddon : IAddon
{
    public const string Kind = "arrived";
    public const string SpareKind = "spare";
    public const string Job = "work";
    public const string Lock = "hold";
    public const int LockRank = 150;
    public const string Late = "late";
    public const string Early = "early";
    public const string AtOnce = "at-once";
    public const string OldPrefix = "old:";
    public const string FailSwitch = "sweep:fail";
    public const string PublishOutcome = "sweep:publish";
    public const string EndedOutcome = "sweep:ended";

    public static readonly TimeSpan LateInterval = TimeSpan.FromMinutes(23);
    public static readonly TimeSpan EarlyInterval = TimeSpan.FromMinutes(17);
    public static readonly TimeSpan EarlyDelay = TimeSpan.FromMinutes(3);
    public static readonly TimeSpan AtOnceInterval = TimeSpan.FromMinutes(19);
    public static readonly TimeSpan MaxStateAge = TimeSpan.FromDays(30);

    public void Configure(IAddonBuilder builder)
    {
        ArgumentNullException.ThrowIfNull(builder);
        builder.AddLibraryType<ComicsType>("comics");
        builder.AddNotificationKind<NoDetails>(Kind);
        builder.AddNotificationKind<NoDetails>(SpareKind);
        builder.Services.AddSingleton(builder.AddLock(Lock, LockRank));
        builder.AddJob<WorkJob>(Job);
        builder.AddTimer<LateTimer>(Late, LateInterval);
        builder.AddTimer<EarlyTimer>(Early, EarlyInterval, EarlyDelay);
        builder.AddTimer<AtOnceTimer>(AtOnce, AtOnceInterval, TimeSpan.Zero);
        builder.Services.AddSingleton<EndedContexts>();
        builder.AddHousekeepingStep<SweepStep>();
    }

    private sealed class WorkJob(IAddonLocks locks, AddonLockKey hold) : IAddonJobHandler
    {
        public async Task RunAsync(IAddonJobContext context, CancellationToken cancellationToken) =>
            await (await locks.AcquireAsync([hold.Key()], cancellationToken)).DisposeAsync();
    }

    private abstract class NotingTimer(string name, IAddonStore store, TimeProvider time) : IAddonTimer
    {
        public async Task RunAsync(CancellationToken cancellationToken)
        {
            var row = "timer:" + name;
            var runs = (await store.GetAsync(AddonStoreTarget.Global(), row, cancellationToken))?.Value.Deserialize<List<DateTimeOffset>>() ?? [];
            runs.Add(time.GetUtcNow());
            await store.SetAsync(AddonStoreTarget.Global(), row, JsonSerializer.SerializeToElement(runs), cancellationToken: cancellationToken);
        }
    }

    private sealed class LateTimer(IAddonStore store, TimeProvider time) : NotingTimer(Late, store, time);

    private sealed class EarlyTimer(IAddonStore store, TimeProvider time) : NotingTimer(Early, store, time);

    private sealed class AtOnceTimer(IAddonStore store, TimeProvider time) : NotingTimer(AtOnce, store, time);

    private sealed class EndedContexts
    {
        public AddonHousekeepingContext? Last { get; set; }
    }

    /// <summary>One batch of two old states per call, then the <c>arrived</c> rows whose dedupe key starts with <see cref="OldPrefix"/>.</summary>
    private sealed class SweepStep(EndedContexts ended) : IAddonHousekeepingStep
    {
        private const int Batch = 2;

        public string Name => "sweep";

        public async Task<AddonHousekeepingResult> RunAsync(AddonHousekeepingContext context, CancellationToken cancellationToken)
        {
            var global = AddonStoreTarget.Global();
            var states = context.FeedStates!;
            var notifications = context.Notifications!;
            if (ended.Last is { } last)
            {
                await NoteAsync(EndedOutcome, () => last.FeedStates!.ListAsync(Guid.CreateVersion7(), cancellationToken: cancellationToken),
                    () => last.Notifications!.DeleteAsync([], cancellationToken), () => last.Store.GetAsync(global, FailSwitch, cancellationToken));
            }
            ended.Last = context;

            var deleted = await states.DeleteOlderThanAsync(context.Now - MaxStateAge, Batch, cancellationToken);
            if (deleted == Batch)
                return new AddonHousekeepingResult(true, deleted);
            var old = (await notifications.ListAsync(Kind, cancellationToken: cancellationToken)).Entries
                .Where(n => n.DedupeKey.StartsWith(OldPrefix, StringComparison.Ordinal)).ToList();
            var removed = await notifications.DeleteAsync([.. old.Select(n => n.Id)], cancellationToken);
            await NoteAsync(PublishOutcome, () => notifications.PublishAsync(new AddonNotificationDraft(Guid.CreateVersion7(), Kind, "new"), cancellationToken));
            if (await context.Store.GetAsync(global, FailSwitch, cancellationToken) is not null)
                throw new InvalidOperationException("sweep fails on request");
            return new AddonHousekeepingResult(false, deleted + removed);

            async Task NoteAsync(string row, params Func<Task>[] calls)
            {
                var outcomes = new List<string>();
                foreach (var call in calls)
                {
                    try
                    {
                        await call();
                        outcomes.Add("ok");
                    }
                    catch (InvalidOperationException)
                    {
                        outcomes.Add("refused");
                    }
                }
                await context.Store.SetAsync(global, row, JsonSerializer.SerializeToElement(string.Join(' ', outcomes)), cancellationToken: cancellationToken);
            }
        }
    }
}

/// <summary>Starts a host with <see cref="HostServiceCaseAddon"/> (id <see cref="Id"/>) on the given clock.</summary>
internal static class HostServiceCase
{
    public const string Id = LoaderContributionTests.AddonId;

    /// <summary>Another addon whose id starts with <see cref="Id"/>, so a prefix without the separator would match it.</summary>
    public const string Neighbour = Id + ".more";

    public static readonly DateTimeOffset Start = new(2026, 12, 28, 9, 0, 0, TimeSpan.Zero);

    public static async Task<ItemHost> StartAsync(PostgresFixture postgres, DatabaseKind kind, TimeProvider clock)
    {
        var (db, _) = await LoaderContributionTests.InstallCaseAsync(postgres, kind, typeof(HostServiceCaseAddon), new JsonObject
        {
            ["libraryTypes"] = new JsonArray("comics"),
            ["engines"] = new JsonArray(Engines.PageReader),
            ["notificationKinds"] = new JsonArray(HostServiceCaseAddon.Kind, HostServiceCaseAddon.SpareKind),
            ["jobs"] = new JsonArray(HostServiceCaseAddon.Job),
            ["locks"] = new JsonArray(HostServiceCaseAddon.Lock),
            ["timers"] = new JsonArray(HostServiceCaseAddon.Late, HostServiceCaseAddon.Early, HostServiceCaseAddon.AtOnce),
            ["steps"] = new JsonArray("sweep"),
        }, new Dictionary<string, string> { ["en"] = """{ "libraryTypes.comics": "Comics" }""" }, ">=1.8 <2");
        return await AddonFixtures.StartAsync(db, s => s.AddSingleton(clock), ("Library:FileWatcher", "false"));
    }

    public static LoadedAddon Addon(ItemHost host) => host.Host.Services.GetRequiredService<AddonRegistry>().Find(Id)
        ?? throw new InvalidOperationException("The case addon did not load:\n" + host.Host.Messages);

    public static T Service<T>(ItemHost host) where T : notnull => Addon(host).Services.GetRequiredService<T>();

    public static async Task<T?> StoredAsync<T>(ItemHost host, string name)
    {
        var row = await Addon(host).Store.GetAsync(AddonStoreTarget.Global(), name, TestContext.Current.CancellationToken);
        return row is null ? default : row.Value.Deserialize<T>();
    }
}
