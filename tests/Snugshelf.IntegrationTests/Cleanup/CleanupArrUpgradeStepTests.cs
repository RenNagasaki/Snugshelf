using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Snugshelf.Cleanup.Runs;
using Snugshelf.Core.Cleanup;
using Snugshelf.Core.Data;
using Snugshelf.Core.Entities;
using Snugshelf.Data.Cleanup;
using Snugshelf.Data.Lifecycle;
using Snugshelf.IntegrationTests.Database;
using Snugshelf.IntegrationTests.Metadata;
using Snugshelf.IntegrationTests.Postgres;
using Snugshelf.Streaming.LiveTv.Schedule.Maintenance;
using static Snugshelf.IntegrationTests.Cleanup.Rules.RuleHostExtensions;

namespace Snugshelf.IntegrationTests.Cleanup;

/// <summary>
/// The one-time upgrade step of D145 (start slot 12, before the resume of <c>Executing</c> candidates): while
/// <c>ServerSettings.ArrOwnershipCheckedAt</c> is null, armed <c>DeleteViaArr</c> and <c>inArrMonitored</c> rules go into DryRun
/// with <c>cleanup.rule.arr_changed</c>, then the marker is set; later starts change nothing. The migration part of the
/// upgrade lives in <c>ArrOwnershipUpgradeTests</c>.
/// </summary>
public sealed class CleanupArrUpgradeStepTests(PostgresFixture postgres)
{
    private static readonly DateTimeOffset T0 = new(2026, 12, 1, 12, 0, 0, TimeSpan.Zero);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static CleanupRule Rule(string name, CleanupAction action, CleanupConditionNode conditions) => new()
    {
        Name = name, NameKey = User.NormalizeName(name), DryRun = false, ArmedAt = T0, GraceDays = 7, Action = action, Scope = CleanupScope.Movie,
        Conditions = CleanupConditions.Write(conditions), CreatedAt = T0, ChangedAt = T0,
    };

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task The_start_step_resets_arr_rules_exactly_once_and_sets_the_marker(DatabaseKind kind)
    {
        var host = await ItemHost.StartAsync(kind, postgres);
        try
        {
            var library = await host.CreateLibraryAsync("Movies", ItemHost.Movies, host.Folder("movies"));
            var viaArr = Rule("Via arr", CleanupAction.DeleteViaManager, And(AddedOver(30)));
            var monitored = Rule("Unmonitored", CleanupAction.NotifyOnly, And(Leaf(CleanupConditionFields.ManagerMonitored, CleanupConditionOps.Equal, false)));
            var plain = Rule("Plain", CleanupAction.NotifyOnly, And(AddedOver(30)));
            var disarmed = Rule("Disarmed", CleanupAction.DeleteViaManager, And(AddedOver(30)));
            disarmed.DryRun = true;
            await using (var db = await host.ContextAsync())
            {
                // A fresh database got its marker on the first start; an upgraded one starts without it.
                Assert.NotNull((await db.ServerSettings.SingleAsync(s => s.Id == ServerSettings.SingletonId, Ct)).ArrOwnershipCheckedAt);
                db.CleanupRules.AddRange(viaArr, monitored, plain, disarmed);
                db.CleanupRuleLibraries.AddRange(new[] { viaArr, monitored, plain, disarmed }.Select(r => new CleanupRuleLibrary { RuleId = r.Id, LibraryId = library.Id }));
                await db.ServerSettings.ExecuteUpdateAsync(u => u.SetProperty(s => s.ArrOwnershipCheckedAt, (DateTimeOffset?)null), Ct);
                await db.SaveChangesAsync(Ct);
            }

            host = await host.RestartAsync();

            async Task<Dictionary<Guid, (bool DryRun, string? Reason)>> StatesAsync()
            {
                await using var db = await host.ContextAsync();
                return await db.CleanupRules.ToDictionaryAsync(r => r.Id, r => (r.DryRun, r.DryRunReason), Ct);
            }
            var after = await StatesAsync();
            Assert.Equal((true, CleanupDryRunReasons.ArrChanged), after[viaArr.Id]);
            Assert.Equal((true, CleanupDryRunReasons.ArrChanged), after[monitored.Id]);
            Assert.Equal((false, (string?)null), after[plain.Id]);
            Assert.Equal((true, (string?)null), after[disarmed.Id]);
            await using (var db = await host.ContextAsync())
            {
                Assert.NotNull((await db.ServerSettings.SingleAsync(s => s.Id == ServerSettings.SingletonId, Ct)).ArrOwnershipCheckedAt);
                Assert.Equal(new[] { viaArr.Id, monitored.Id }.Select(CleanupRuleTransitions.NoticeScope).Order(StringComparer.Ordinal),
                    (await db.AdminNotices.Where(n => n.Code == CleanupDryRunReasons.ArrChanged).Select(n => n.Scope).ToListAsync(Ct)).Order(StringComparer.Ordinal));
                // The admin arms them again; the marker keeps the next starts from touching them.
                await db.CleanupRules.Where(r => r.Id == viaArr.Id || r.Id == monitored.Id)
                    .ExecuteUpdateAsync(u => u.SetProperty(r => r.DryRun, false).SetProperty(r => r.DryRunReason, (string?)null), Ct);
            }

            host = await host.RestartAsync();
            var step = host.Host.Services.GetServices<IStartupStep>().OfType<ArrOwnershipUpgradeStep>().Single();
            await step.RunAsync(Ct);

            var again = await StatesAsync();
            Assert.All(new[] { viaArr.Id, monitored.Id, plain.Id }, id => Assert.Equal((false, (string?)null), again[id]));
            // Same slot as the resume of Executing candidates and the unavailable library type steps, and it runs first there
            // (steps of a slot are ordered by name).
            var slot = host.Host.Services.GetServices<IStartupStep>().Where(s => s.Slot == StartupSlots.CleanupRuns).OrderBy(s => s.Name, StringComparer.Ordinal).ToList();
            Assert.Equal([typeof(ArrOwnershipUpgradeStep), typeof(LibraryTypeUnavailableStep), typeof(ManagerUnavailableStep), typeof(CleanupStartupStep), typeof(FillersUnavailableStep)],
                slot.Select(s => s.GetType()));
        }
        finally
        {
            await host.DisposeAsync();
        }
    }
}
