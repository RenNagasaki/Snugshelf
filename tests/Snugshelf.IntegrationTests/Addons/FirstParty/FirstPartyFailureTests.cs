using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Snugshelf.Core.Data;
using Snugshelf.Core.Security;
using Snugshelf.IntegrationTests.Addons.Loading;
using Snugshelf.IntegrationTests.Database;
using Snugshelf.IntegrationTests.Postgres;
using Snugshelf.Server.Addons;
using Snugshelf.Server.Addons.Loading;
using static Snugshelf.IntegrationTests.Addons.FirstParty.FirstPartyHost;

namespace Snugshelf.IntegrationTests.Addons.FirstParty;

/// <summary>
/// The "Failure" criterion (work package scope items 7 and 10): a bundled version that fails at load rolls back, its
/// <c>addon.update_failed</c> notice names its content digest and holds it back at later starts until the notice is
/// acknowledged or the image ships another digest. Both providers.
/// </summary>
public sealed class FirstPartyFailureTests(PostgresFixture postgres)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static void NotStarted(IServiceCollection services)
    {
        services.RemoveAll<IAddonLoaderSeam>();
        services.AddSingleton<IAddonLoaderSeam>(new TestLoaderSeam { Started = false });
    }

    private static async Task<(Listed Listed, string? Ping)> ReadAsync(Metadata.ItemHost host) => (await ListedAsync(host), await PingAsync(host));

    private static readonly (Listed, string?) InstalledLoaded = (new Listed("1.0.0", "loaded", null, false, null), "1.0.0");

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task A_failing_pending_version_rolls_back_and_is_not_committed_again_by_the_next_two_starts(DatabaseKind kind)
    {
        var h = await CreateAsync(kind, postgres);
        await h.StartOnceAsync(h.Bundle(h.Package("1.0.0")));
        var failing = h.Package("1.1.0", failConfigure: true);
        var digest = await DigestAsync(failing);
        var bundle = h.Bundle(failing);

        var first = await h.StartOnceAsync(bundle, ReadAsync);
        var notice = Assert.Single(await h.NoticesAsync(AddonErrors.UpdateFailed));
        var auditsAfterFirst = (await h.AuditsAsync()).Count;
        var second = await h.StartOnceAsync(bundle, ReadAsync);
        await using var third = await h.StartAsync(bundle);

        Assert.Equal((InstalledLoaded, InstalledLoaded), (first, second));
        Assert.Equal(InstalledLoaded, await ReadAsync(third));
        Assert.EndsWith(" content digest " + digest, notice.Message, StringComparison.Ordinal);
        Assert.Contains("Configure threw InvalidOperationException: fail-configure", notice.Message, StringComparison.Ordinal);
        Assert.Equal(2, auditsAfterFirst);
        Assert.Equal([SecurityAuditKind.AddonInstalled, SecurityAuditKind.AddonUpdated], (await h.AuditsAsync()).Select(a => a.Kind));
        var kept = Assert.Single(await h.NoticesAsync(AddonErrors.UpdateFailed));
        Assert.Equal((notice.Message, (DateTimeOffset?)null), (kept.Message, kept.AcknowledgedAt));
        Assert.False(Directory.Exists(h.VersionFolder("1.1.0")));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task After_acknowledging_the_notice_the_next_start_retries_the_held_back_version(DatabaseKind kind)
    {
        var h = await CreateAsync(kind, postgres);
        await h.StartOnceAsync(h.Bundle(h.Package("1.0.0")));
        var bundle = h.Bundle(h.Package("1.1.0", failConfigure: true));
        await h.StartOnceAsync(bundle);
        await h.AcknowledgeAsync(AddonErrors.UpdateFailed);

        await using var host = await h.StartAsync(bundle);

        Assert.Equal(InstalledLoaded, await ReadAsync(host));
        Assert.Equal([SecurityAuditKind.AddonInstalled, SecurityAuditKind.AddonUpdated, SecurityAuditKind.AddonUpdated],
            (await h.AuditsAsync()).Select(a => a.Kind));
        var reopened = Assert.Single(await h.NoticesAsync(AddonErrors.UpdateFailed));
        Assert.Equal(((DateTimeOffset?)null, 2), (reopened.AcknowledgedAt, reopened.Count));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task A_new_image_with_another_digest_is_committed_despite_the_open_notice_and_its_load_clears_it(DatabaseKind kind)
    {
        var h = await CreateAsync(kind, postgres);
        await h.StartOnceAsync(h.Bundle(h.Package("1.0.0")));
        await h.StartOnceAsync(h.Bundle(h.Package("1.1.0", failConfigure: true)));

        await using var host = await h.StartAsync(h.Bundle(h.Package("1.1.0", marker: "fixed")));

        Assert.Equal((new Listed("1.1.0", "loaded", null, false, null), "1.1.0"), await ReadAsync(host));
        Assert.Empty(await h.NoticesAsync(AddonErrors.UpdateFailed));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task A_pending_version_whose_start_did_not_complete_is_discarded_and_not_retried(DatabaseKind kind)
    {
        var h = await CreateAsync(kind, postgres);
        await h.StartOnceAsync(h.Bundle(h.Package("1.0.0")));
        var pending = h.Package("1.1.0");
        var bundle = h.Bundle(pending);
        var aborted = await h.StartOnceAsync(bundle, PingAsync, NotStarted);
        var discarded = await h.StartOnceAsync(bundle, ReadAsync);
        var notice = Assert.Single(await h.NoticesAsync(AddonErrors.UpdateFailed));

        await using var host = await h.StartAsync(bundle);

        Assert.Equal("1.1.0", aborted);
        Assert.Equal((InstalledLoaded, InstalledLoaded), (discarded, await ReadAsync(host)));
        Assert.Contains(AddonLoader.DidNotCompleteStart, notice.Message, StringComparison.Ordinal);
        Assert.EndsWith(" content digest " + await DigestAsync(pending), notice.Message, StringComparison.Ordinal);
        Assert.Equal([SecurityAuditKind.AddonInstalled, SecurityAuditKind.AddonUpdated], (await h.AuditsAsync()).Select(a => a.Kind));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task A_lower_version_below_the_stored_store_schema_leaves_the_installed_version_running(DatabaseKind kind)
    {
        var h = await CreateAsync(kind, postgres);
        await h.StartOnceAsync(h.Bundle(h.Package("1.1.0", storeSchemaVersion: 2)));
        var lower = h.Package("1.0.0", storeSchemaVersion: 1);
        var bundle = h.Bundle(lower);

        var first = await h.StartOnceAsync(bundle, ReadAsync);
        var notice = Assert.Single(await h.NoticesAsync(AddonErrors.UpdateFailed));
        await using var host = await h.StartAsync(bundle);

        var running = (new Listed("1.1.0", "loaded", null, false, null), "1.1.0");
        Assert.Equal((running, running), (first, await ReadAsync(host)));
        Assert.Contains("The stored data has store schema version 2", notice.Message, StringComparison.Ordinal);
        Assert.EndsWith(" content digest " + await DigestAsync(lower), notice.Message, StringComparison.Ordinal);
        Assert.Equal(2, (await h.StateAsync()).StoreSchemaVersion);
        Assert.Equal([SecurityAuditKind.AddonInstalled, SecurityAuditKind.AddonUpdated], (await h.AuditsAsync()).Select(a => a.Kind));
    }
}
