using Microsoft.EntityFrameworkCore;
using Snugshelf.Core.Entities;
using Snugshelf.Data;
using Snugshelf.Data.Addons;

namespace Snugshelf.Data.Tests.Addons;

/// <summary>Rules of the addon store that need no database (ADDONS.md 6.2, work package scope items 1 and 5).</summary>
public sealed class AddonStoreRulesTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public void Every_scope_carries_exactly_the_ids_the_table_requires()
    {
        Guid library = Guid.NewGuid(), item = Guid.NewGuid(), user = Guid.NewGuid();
        AddonStoreScope[] scopes =
        [
            AddonStoreScope.Global, AddonStoreScope.Library(library), AddonStoreScope.Item(item), AddonStoreScope.User(user),
            AddonStoreScope.UserItem(user, item),
        ];

        var ids = scopes.Select(s => (s.Scope, s.LibraryId, s.ItemId, s.UserId)).ToList();

        Assert.Equal(
        [
            (AddonDataScope.Global, (Guid?)null, (Guid?)null, (Guid?)null),
            (AddonDataScope.Library, library, null, null),
            (AddonDataScope.Item, null, item, null),
            (AddonDataScope.User, null, null, user),
            (AddonDataScope.UserItem, null, item, user),
        ], ids);
        Assert.All(scopes, s => Assert.Equal(AddonData.RequiredIds(s.Scope), (s.LibraryId.HasValue, s.ItemId.HasValue, s.UserId.HasValue)));
    }

    [Theory]
    [InlineData("")]
    [InlineData("$secret:token")]
    [InlineData("$own")]
    public void Keys_that_are_empty_or_start_with_the_reserved_prefix_are_refused(string key) =>
        Assert.ThrowsAny<ArgumentException>(() => AddonStoreService.ValidateKey(key));

    [Fact]
    public void A_key_of_200_characters_is_accepted_and_201_refused()
    {
        AddonStoreService.ValidateKey(new string('k', 200));
        Assert.Throws<ArgumentException>(() => AddonStoreService.ValidateKey(new string('k', 201)));
    }

    [Fact]
    public void Refusals_carry_their_store_codes()
    {
        var codes = Enum.GetValues<AddonStoreStatus>().Select(s => new AddonStoreResult(s).Code).ToList();

        Assert.Equal([null, "addon.store_not_found", "addon.store_conflict", "addon.store_limit"], codes);
    }

    [Fact]
    public void A_merge_callback_belongs_to_the_custom_policy_only()
    {
        AddonCustomMerge merge = (_, conflict, _) => Task.FromResult(conflict.Target.Value);

        Assert.Throws<ArgumentException>(() => new AddonMergeRule(AddonMergePolicy.Custom));
        Assert.Throws<ArgumentException>(() => new AddonMergeRule(AddonMergePolicy.KeepNewer, merge));
        Assert.Equal(AddonMergePolicy.Custom, new AddonMergeRule(AddonMergePolicy.Custom, merge).Policy);
        Assert.Equal(AddonMergePolicy.KeepTarget, new NoAddonMergePolicies().Resolve("org.example.books", "any").Policy);
    }

    [Fact]
    public async Task Guard_names_the_addon_and_keeps_the_original_exception()
    {
        var inner = new InvalidOperationException("boom");

        var failure = await Assert.ThrowsAsync<AddonFailureException>(() =>
            AddonFailureException.GuardAsync("org.example.books", () => Task.FromException(inner), Ct));

        Assert.Equal(("org.example.books", (Exception)inner), (failure.AddonId, failure.InnerException!));
        Assert.Contains("org.example.books", failure.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Guard_passes_cancellation_of_the_core_operation_and_an_inner_addon_failure_through()
    {
        using var cancelled = new CancellationTokenSource();
        await cancelled.CancelAsync();
        var nested = new AddonFailureException("org.example.inner", new InvalidOperationException("inner"));

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            AddonFailureException.GuardAsync("org.example.books", () => Task.FromCanceled(cancelled.Token), cancelled.Token));
        var passed = await Assert.ThrowsAsync<AddonFailureException>(() =>
            AddonFailureException.GuardAsync("org.example.outer", () => Task.FromException(nested), Ct));

        Assert.Same(nested, passed);
    }

    [Fact]
    public async Task Guard_wraps_a_cancellation_the_core_did_not_ask_for()
    {
        var failure = await Assert.ThrowsAsync<AddonFailureException>(() =>
            AddonFailureException.GuardAsync("org.example.books", () => Task.FromException(new OperationCanceledException()), Ct));

        Assert.IsType<OperationCanceledException>(failure.InnerException);
    }

    [Theory]
    [InlineData(2, 2, AddonStoreUpgradeOutcome.Unchanged)]
    [InlineData(3, 2, AddonStoreUpgradeOutcome.StoredNewer)]
    [InlineData(1, 2, AddonStoreUpgradeOutcome.UpgradeMissing)]
    public async Task Upgrade_decisions_without_a_write(int stored, int target, AddonStoreUpgradeOutcome expected)
    {
        var runner = new AddonStoreUpgradeRunner(new NoDatabase(), TimeProvider.System);

        var outcome = await runner.RunAsync("org.example.books", stored, target, upgrade: null, Ct);

        Assert.Equal(expected, outcome);
    }

    [Fact]
    public async Task A_stored_newer_schema_is_refused_before_the_upgrade_runs()
    {
        var runner = new AddonStoreUpgradeRunner(new NoDatabase(), TimeProvider.System);
        var ran = false;

        var outcome = await runner.RunAsync("org.example.books", 3, 2, (_, _, _, _) =>
        {
            ran = true;
            return Task.CompletedTask;
        }, Ct);

        Assert.Equal((AddonStoreUpgradeOutcome.StoredNewer, false), (outcome, ran));
    }

    private sealed class NoDatabase : IDbContextFactory<SnugshelfDbContext>
    {
        public SnugshelfDbContext CreateDbContext() => throw new InvalidOperationException("No database in this test.");
    }
}
