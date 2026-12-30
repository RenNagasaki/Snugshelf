using System.Net;
using System.Text.Json.Nodes;
using Snugshelf.Core.Data;
using Snugshelf.IntegrationTests.Database;
using Snugshelf.IntegrationTests.Postgres;
using Snugshelf.Metadata.Refresh;

namespace Snugshelf.IntegrationTests.Addons.TmdbNfoUnavailable;

/// <summary>The time between disabling an addon and the restart: it is still loaded, but no provider of it is asked. Both databases.</summary>
public sealed class UntilRestartTests(PostgresFixture postgres)
{
    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task With_tmdb_disabled_discover_is_off_at_once_and_a_refresh_applies_nfo_and_loses_nothing(DatabaseKind kind)
    {
        await using var scene = await TmdbNfoScene.StartAsync(kind, postgres);
        var before = await scene.RowsAsync();
        var identity = await scene.IdentityAsync();
        await scene.SetEnabledAsync(AddonFixtures.TmdbId, false);
        scene.MarkCalls();

        Assert.Equal((false, true), await SwitchedAsync(scene, AddonFixtures.TmdbId));
        await CatalogueOff.AssertOperationsAsync(scene);
        await CatalogueOff.AssertStoredEntriesAsync(scene);
        await CatalogueOff.AssertViewsAsync(scene);
        await CatalogueOff.AssertPosterIsDeliveredAsync(scene);
        await File.WriteAllTextAsync(scene.MatrixNfoPath, SceneSources.MatrixNfoChanged, TestContext.Current.CancellationToken);
        await scene.RefreshAllAsync();

        Assert.Equal(SceneRows.NfoColumns, SceneRows.ColumnsOf(scene.Matrix, (await scene.RowsAsync()).ChangesSince(before)));
        Assert.Empty(await scene.MissingImageFilesAsync());
        Assert.Equal(identity, await scene.IdentityAsync());
        await CatalogueOff.AssertLibraryTitleCanBeRecommendedAsync(scene);
        Assert.Empty(scene.TmdbCalls);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task With_nfo_disabled_a_refresh_no_longer_reads_the_files(DatabaseKind kind)
    {
        await using var scene = await TmdbNfoScene.StartAsync(kind, postgres);
        var before = await scene.RowsAsync();
        await scene.SetEnabledAsync(AddonFixtures.NfoId, false);

        Assert.Equal((false, true), await SwitchedAsync(scene, AddonFixtures.NfoId));
        await scene.RefreshAllAsync();

        var after = await scene.RowsAsync();
        Assert.Empty(after.EmptiedSince(before));
        Assert.Contains($"Item {scene.Matrix}.Title: \"The Matrix NFO\" -> \"The Matrix\"", after.ChangesSince(before));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task With_both_disabled_a_refresh_changes_nothing_and_a_match_answers_409_no_provider(DatabaseKind kind)
    {
        await using var scene = await TmdbNfoScene.StartAsync(kind, postgres);
        var before = await scene.RowsAsync();
        await scene.SetEnabledAsync(AddonFixtures.TmdbId, false);
        await scene.SetEnabledAsync(AddonFixtures.NfoId, false);
        scene.Clock.Advance(TimeSpan.FromMinutes(5));

        Assert.Equal(6, (await scene.RefreshAsync(scene.Movies)).GetProperty(MetadataRefreshJobHandler.NoProviderResult).GetInt64());
        Assert.Equal(1, (await scene.RefreshAsync(scene.Shows)).GetProperty(MetadataRefreshJobHandler.NoProviderResult).GetInt64());
        var refused = (HttpStatusCode.Conflict, "metadata.no_provider");
        Assert.Equal(refused, await scene.ProblemAsync(HttpMethod.Post, $"/items/{scene.Matrix}/match", new { provider = "tmdb", value = "604" }));
        Assert.Equal(refused, await scene.ProblemAsync(HttpMethod.Get, $"/items/{scene.Matrix}/match/candidates"));

        Assert.Empty((await scene.RowsAsync()).ChangesSince(before, stamps: true));
    }

    private static async Task<(bool Enabled, bool RestartPending)> SwitchedAsync(TmdbNfoScene scene, string addonId)
    {
        var addon = (await scene.JsonAsync("/addons"))["addons"]!.AsArray().Single(a => (string)a!["id"]! == addonId)!;
        return ((bool)addon["enabled"]!, (bool)addon["restartPending"]!);
    }
}
