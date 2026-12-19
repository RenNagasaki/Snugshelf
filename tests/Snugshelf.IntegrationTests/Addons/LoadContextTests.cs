using System.Reflection;
using Snugshelf.Addons.Abstractions;
using Snugshelf.Core.Data;
using Snugshelf.IntegrationTests.Database;
using Snugshelf.IntegrationTests.Metadata;
using Snugshelf.IntegrationTests.Postgres;

namespace Snugshelf.IntegrationTests.Addons;

/// <summary>
/// The permanent load-context test of ADDONS.md 11 (plan <c>m8-addon-loader</c> T6, criterion "Load context"): the
/// fixtures Old and New carry different versions of the conflict library Humanizer.Core and run side by side, each
/// with its own version, both on the host's contract assembly. Both providers.
/// </summary>
public sealed class LoadContextTests(PostgresFixture postgres)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private sealed record ConflictInfo(string AddonId, string LibraryVersion, string LibraryLoadContext, Guid AbstractionsMvid,
        string AbstractionsLoadContext, string Humanized);

    private static string LibraryVersionIn(AddonFixture fixture) =>
        AssemblyName.GetAssemblyName(Path.Combine(fixture.Output, "Humanizer.dll")).Version!.ToString();

    private static async Task<ConflictInfo> InfoAsync(ItemHost host, AddonFixture fixture) =>
        await host.ReadAsync<ConflictInfo>(await host.AddonAsync(HttpMethod.Get, fixture.Id, "info"));

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Two_addons_with_conflicting_library_versions_each_run_their_own_on_the_host_contract(DatabaseKind kind)
    {
        await using var host = await AddonFixtures.StartWithAsync(kind, postgres, AddonFixture.Old, AddonFixture.New);

        var old = await InfoAsync(host, AddonFixture.Old);
        var @new = await InfoAsync(host, AddonFixture.New);

        var contract = typeof(IAddon).Assembly.ManifestModule.ModuleVersionId;
        Assert.NotEqual(LibraryVersionIn(AddonFixture.Old), LibraryVersionIn(AddonFixture.New));
        Assert.Equal(
            new ConflictInfo(AddonFixture.Old.Id, LibraryVersionIn(AddonFixture.Old), "addon:" + AddonFixture.Old.Id, contract, "Default", old.Humanized),
            old);
        Assert.Equal(new ConflictInfo(AddonFixture.New.Id, LibraryVersionIn(AddonFixture.New), "addon:" + AddonFixture.New.Id, contract, "Default", @new.Humanized), @new);
        Assert.Equal(["conflict library probe", "conflict library probe"], [old.Humanized, @new.Humanized]);
    }
}
