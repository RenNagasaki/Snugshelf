using Snugshelf.Core.Data;
using Snugshelf.Core.Entities;
using Snugshelf.IntegrationTests.Database;
using Snugshelf.IntegrationTests.Postgres;

namespace Snugshelf.IntegrationTests.Addons.Loading;

/// <summary>A row without its folder: the loader keeps the reason of a row that is already <c>missing</c>. Both providers.</summary>
public sealed class MissingStateTests(PostgresFixture postgres)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task A_missing_row_keeps_its_reason_and_a_loaded_row_without_folder_gets_the_folder_reason(DatabaseKind kind)
    {
        var db = await TestDatabase.CreateAsync(kind, postgres, Ct);
        await AddonFixtures.AddStateAsync(db, LoadingHost.Id, LoadingHost.Installed);
        await LoadingHost.UpdateAsync(db, u => u.SetProperty(a => a.Status, AddonStatus.Missing).SetProperty(a => a.Reason, "The addon was removed."));
        await AddonFixtures.AddStateAsync(db, AddonFixture.Old.Id, AddonFixture.Old.Version);

        await using var host = await LoadingHost.StartAsync(db);

        var removed = await AddonFixtures.StateAsync(db, LoadingHost.Id);
        var other = await AddonFixtures.StateAsync(db, AddonFixture.Old.Id);
        Assert.Equal((AddonStatus.Missing, "The addon was removed."), (removed.Status, removed.Reason));
        Assert.Equal((AddonStatus.Missing, "The folder of version 1.0.0 is not installed."), (other.Status, other.Reason));
    }
}
