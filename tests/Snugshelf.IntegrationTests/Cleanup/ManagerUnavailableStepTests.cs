using System.Net;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Snugshelf.Cleanup.Api;
using Snugshelf.Cleanup.Runs;
using Snugshelf.Core.Cleanup;
using Snugshelf.Core.Data;
using Snugshelf.Core.Entities;
using Snugshelf.Data.Cleanup;
using Snugshelf.IntegrationTests.Database;
using Snugshelf.IntegrationTests.Metadata;
using Snugshelf.IntegrationTests.Postgres;
using static Snugshelf.IntegrationTests.Cleanup.Rules.RuleHostExtensions;

namespace Snugshelf.IntegrationTests.Cleanup;

/// <summary>
/// ADDONS.md 9.2 for media managers (plan <c>m8-ext-requests-managers</c> decision 10) on both providers: the start step
/// <c>cleanup-manager-unavailable</c> puts the armed rules that depend on manager ownership into DryRun while a manager row
/// lacks its manager, and arming a rule with <c>managerMonitored</c> is refused then, whatever its action.
/// </summary>
public sealed class ManagerUnavailableStepTests(PostgresFixture postgres)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static CleanupConditionNode Monitored(bool value) =>
        And(AddedOver(30), Leaf(CleanupConditionFields.ManagerMonitored, CleanupConditionOps.Equal, value));

    private static async Task<Guid> UnavailableManagerRowAsync(ItemHost host)
    {
        var row = new ExternalService
        {
            AddonId = "org.example.gone", Kind = "vault", Name = "Vault", BaseUrl = "http://vault.test", SecretEncrypted = "",
            Points = "media-manager", CreatedAt = DateTimeOffset.UtcNow,
        };
        await using var db = await host.ContextAsync();
        db.ExternalServices.Add(row);
        await db.SaveChangesAsync(Ct);
        return row.Id;
    }

    private static async Task RemoveRowAsync(ItemHost host, Guid id)
    {
        await using var db = await host.ContextAsync();
        await db.ExternalServices.Where(s => s.Id == id).ExecuteDeleteAsync(Ct);
    }

    private static async Task<CleanupRule> RuleAsync(ItemHost host, string name, CleanupScope scope, CleanupAction action, CleanupConditionNode conditions,
        Guid library, bool armed)
    {
        var rule = new CleanupRule
        {
            Name = name, NameKey = name.ToUpperInvariant(), Scope = scope, Action = action, Conditions = CleanupConditions.Write(conditions),
            DryRun = !armed, ArmedAt = armed ? DateTimeOffset.UtcNow : null,
        };
        await using var db = await host.ContextAsync();
        db.CleanupRules.Add(rule);
        db.CleanupRuleLibraries.Add(new CleanupRuleLibrary { RuleId = rule.Id, LibraryId = library });
        await db.SaveChangesAsync(Ct);
        return rule;
    }

    private static async Task<Dictionary<Guid, (bool DryRun, string? Reason)>> StatesAsync(ItemHost host)
    {
        await using var db = await host.ContextAsync();
        return await db.CleanupRules.AsNoTracking().ToDictionaryAsync(r => r.Id, r => (r.DryRun, r.DryRunReason), Ct);
    }

    private static async Task<List<string>> NoticeScopesAsync(ItemHost host)
    {
        await using var db = await host.ContextAsync();
        return (await db.AdminNotices.AsNoTracking().Where(n => n.Code == CleanupDryRunReasons.ManagerUnavailable).Select(n => n.Scope).ToListAsync(Ct))
            .Order(StringComparer.Ordinal).ToList();
    }

    private static ManagerUnavailableStep Step(ItemHost host) => ActivatorUtilities.CreateInstance<ManagerUnavailableStep>(host.Host.Services);

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task The_step_puts_armed_manager_rules_into_dry_run_while_a_manager_row_lacks_its_manager_and_they_stay_there(DatabaseKind kind)
    {
        await using var host = await ItemHost.StartAsync(kind, postgres);
        var movies = await host.CreateLibraryAsync("Movies", ItemHost.Movies, host.Folder("movies"));
        var shows = await host.CreateLibraryAsync("Shows", ItemHost.Shows, host.Folder("shows"));
        var viaManager = await RuleAsync(host, "via", CleanupScope.Movie, CleanupAction.DeleteViaManager, And(AddedOver(30)), movies.Id, armed: true);
        var monitored = await RuleAsync(host, "monitored", CleanupScope.Show, CleanupAction.NotifyOnly, Monitored(false), shows.Id, armed: true);
        var plain = await RuleAsync(host, "plain", CleanupScope.Movie, CleanupAction.DeleteFiles, And(AddedOver(30)), movies.Id, armed: true);
        var draft = await RuleAsync(host, "draft", CleanupScope.Movie, CleanupAction.NotifyOnly, Monitored(true), movies.Id, armed: false);
        var step = Step(host);

        // The built-in manager serves movies and series and no row lacks its manager: nothing moves.
        await step.RunAsync(Ct);
        var before = await StatesAsync(host);
        Assert.All(new[] { viaManager.Id, monitored.Id, plain.Id }, id => Assert.Equal((false, (string?)null), before[id]));
        Assert.Equal((true, (string?)null), before[draft.Id]);
        Assert.Empty(await NoticeScopesAsync(host));

        var gone = await UnavailableManagerRowAsync(host);
        await step.RunAsync(Ct);

        var after = await StatesAsync(host);
        Assert.Equal((true, CleanupDryRunReasons.ManagerUnavailable), after[viaManager.Id]);
        Assert.Equal((true, CleanupDryRunReasons.ManagerUnavailable), after[monitored.Id]);
        Assert.Equal((false, (string?)null), after[plain.Id]);
        Assert.Equal((true, (string?)null), after[draft.Id]);
        Assert.Equal(new[] { viaManager.Id, monitored.Id }.Select(CleanupRuleTransitions.NoticeScope).Order(StringComparer.Ordinal), await NoticeScopesAsync(host));

        // The addon is back (its row no longer lacks a manager): the rules stay in DryRun until the admin arms them (D145 (4)).
        await RemoveRowAsync(host, gone);
        await step.RunAsync(Ct);
        var back = await StatesAsync(host);
        Assert.Equal((true, CleanupDryRunReasons.ManagerUnavailable), back[viaManager.Id]);
        Assert.Equal((true, CleanupDryRunReasons.ManagerUnavailable), back[monitored.Id]);
        Assert.Equal((false, (string?)null), back[plain.Id]);

        // Slot 12, after the one-time ownership upgrade and before the resume of Executing candidates (ordered by name).
        var upgrade = ActivatorUtilities.CreateInstance<ArrOwnershipUpgradeStep>(host.Host.Services);
        var resume = host.Host.Services.GetServices<Snugshelf.Data.Lifecycle.IStartupStep>().OfType<CleanupStartupStep>().Single();
        Assert.Equal((upgrade.Slot, upgrade.Slot), (step.Slot, resume.Slot));
        Assert.Equal([upgrade.Name, step.Name, resume.Name], new[] { resume.Name, step.Name, upgrade.Name }.Order(StringComparer.Ordinal));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Arming_a_rule_with_managerMonitored_is_refused_while_a_manager_row_lacks_its_manager(DatabaseKind kind)
    {
        await using var host = await ItemHost.StartAsync(kind, postgres);
        var shows = await host.CreateLibraryAsync("Shows", ItemHost.Shows, host.Folder("shows"));
        var monitored = await RuleAsync(host, "monitored", CleanupScope.Show, CleanupAction.NotifyOnly, Monitored(false), shows.Id, armed: false);
        var plain = await RuleAsync(host, "plain", CleanupScope.Show, CleanupAction.NotifyOnly, And(AddedOver(30)), shows.Id, armed: false);
        var gone = await UnavailableManagerRowAsync(host);

        Assert.Equal(CleanupErrors.RuleManagerUnavailable,
            await ProblemCodeAsync(await host.SendJsonAsync(HttpMethod.Post, $"/cleanup/rules/{monitored.Id}/arm"), HttpStatusCode.Conflict));
        Assert.Equal((true, (string?)null), (await StatesAsync(host))[monitored.Id]);
        // A rule that does not ask the managers arms as before.
        Assert.False((await host.ReadAsync<CleanupRuleView>(await host.SendJsonAsync(HttpMethod.Post, $"/cleanup/rules/{plain.Id}/arm"))).DryRun);

        await RemoveRowAsync(host, gone);
        Assert.False((await host.ReadAsync<CleanupRuleView>(await host.SendJsonAsync(HttpMethod.Post, $"/cleanup/rules/{monitored.Id}/arm"))).DryRun);
    }
}
