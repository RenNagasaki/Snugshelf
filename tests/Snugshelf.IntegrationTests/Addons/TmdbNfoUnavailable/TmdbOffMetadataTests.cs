using System.Net;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Snugshelf.Core.Data;
using Snugshelf.Core.Entities;
using Snugshelf.IntegrationTests.Database;
using Snugshelf.IntegrationTests.Metadata;
using Snugshelf.IntegrationTests.Postgres;
using Snugshelf.Metadata.Refresh;

namespace Snugshelf.IntegrationTests.Addons.TmdbNfoUnavailable;

/// <summary><c>snugshelf.tmdb</c> off at the start: refresh, stored ids and settings, and the refresh after it is on again. Both databases.</summary>
public sealed class TmdbOffMetadataTests(PostgresFixture postgres)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task A_refresh_applies_the_nfo_values_loses_nothing_of_tmdb_and_enabled_again_the_state_of_before_is_back(DatabaseKind kind)
    {
        await using var scene = await TmdbNfoScene.StartAsync(kind, postgres);
        var before = await scene.RowsAsync();
        var identity = await scene.IdentityAsync();
        await AssertTmdbValuesAsync(scene);

        await scene.RestartAsync(tmdb: false, nfo: true, () => File.WriteAllText(scene.MatrixNfoPath, SceneSources.MatrixNfoChanged));

        Assert.Equal(["nfo"], (await scene.JsonAsync("/metadata-providers"))["providers"]!.AsArray().Select(p => (string)p!["id"]!));
        foreach (var library in new[] { scene.Movies, scene.Shows, scene.Series })
            Assert.Equal(0, (await scene.RefreshAsync(library)).GetProperty(MetadataRefreshJobHandler.NoProviderResult).GetInt64());

        var changes = (await scene.RowsAsync()).ChangesSince(before);
        Assert.Equal(SceneRows.NfoColumns, SceneRows.ColumnsOf(scene.Matrix, changes));
        Assert.Contains($"Item {scene.Matrix}.Title: \"The Matrix NFO\" -> \"The Matrix Reworked\"", changes);
        Assert.Contains($"Item {scene.Matrix}.Summary: \"A hacker learns the truth.\" -> \"From the NFO.\"", changes);
        Assert.Empty(await scene.MissingImageFilesAsync());
        Assert.Equal(identity, await scene.IdentityAsync());
        Assert.Empty(scene.TmdbCalls);

        await scene.RestartAsync(tmdb: true, nfo: true, () => File.WriteAllText(scene.MatrixNfoPath, SceneSources.MatrixNfo));
        await scene.RefreshAllAsync();

        Assert.Empty((await scene.RowsAsync()).ChangesSince(before));
        Assert.Empty(await scene.MissingImageFilesAsync());
        Assert.Equal(identity, await scene.IdentityAsync());
    }

    /// <summary>The scene holds each kind of value the criterion names, so the comparison of the rows can miss none.</summary>
    private static async Task AssertTmdbValuesAsync(TmdbNfoScene scene)
    {
        await using var db = await scene.Host.ContextAsync();
        var ids = (await db.ExternalIds.AsNoTracking().ToListAsync(Ct)).ToLookup(e => e.ItemId, e => $"{e.Provider}:{e.Value}");
        string Ids(Guid item) => string.Join(' ', ids[item].Order(StringComparer.Ordinal));
        Assert.Equal(
            ["imdb:tt0133093 tmdb:603", "imdb:tt1160419 tmdb:438631", "imdb:tt0113277 tmdb:949", "", "", "tmdb:8195", "imdb:tt0944947 tmdb:1399 tvdb:121361", "tmdb:2000 tvdb:555000", "tmdb:3000"],
            scene.Titles.Select(Ids));
        Assert.Equal(("imdb:tt0009001 tmdb:9001", "tmdb:9002", "tmdb:8001"), (Ids(scene.Arrival), Ids(scene.Departure), Ids(scene.Spark)));
        Assert.Equal([$"{scene.Matrix} The Matrix Collection", $"{scene.Dune} Dune Collection"],
            (await (from link in db.ItemCollections
                    join collection in db.Collections on link.CollectionId equals collection.Id
                    orderby collection.Name descending
                    select new { link.ItemId, collection.Name }).ToListAsync(Ct)).Select(c => $"{c.ItemId} {c.Name}"));
        var credits = await (from credit in db.Credits
                             join person in db.People on credit.PersonId equals person.Id
                             select new { credit.ItemId, credit.Order, person.Name }).ToListAsync(Ct);
        string Credits(Guid item) => string.Join(", ", credits.Where(c => c.ItemId == item).OrderBy(c => c.Order).Select(c => c.Name));
        Assert.Equal(("Keanu Reeves, Lana Wachowski", "Zendaya, Al Pacino", "Al Pacino", "Kit Harington", "Guest One, Tim Director"),
            (Credits(scene.Matrix), Credits(scene.Dune), Credits(scene.Heat), Credits(scene.Harbor), Credits(scene.Arrival)));
        var images = await db.ItemImages.AsNoTracking().ToListAsync(Ct);
        foreach (var (item, kinds) in new[]
        {
            (scene.Matrix, "Backdrop,Poster"), (scene.Harbor, "Backdrop,Poster"), (scene.HarborSeason, "Poster"), (scene.Departure, "Thumb"), (scene.Spark, "Thumb"),
        })
            Assert.Equal((item, kinds), (item, string.Join(',', images.Where(i => i.ItemId == item).Select(i => i.Kind.ToString()).Order(StringComparer.Ordinal))));
        Assert.Equal("Departure", await db.Items.Where(i => i.Id == scene.Departure).Select(i => i.Title).SingleAsync(Ct));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Stored_provider_lists_and_orderings_pass_unchanged_and_new_ones_naming_tmdb_are_refused(DatabaseKind kind)
    {
        await using var scene = await TmdbNfoScene.StartAsync(kind, postgres);
        using (var stored = await PutSettingsAsync(scene, new { metadataProviders = new[] { "nfo", "tmdb" }, episodeOrdering = "tmdb.aired" }))
            Assert.True(stored.IsSuccessStatusCode, await stored.Content.ReadAsStringAsync(Ct));
        await scene.Host.WaitForIdleAsync(Snugshelf.Core.Jobs.JobKinds.MetadataRefresh);
        await scene.RestartAsync(tmdb: false, nfo: true);

        using (var unchanged = await PutSettingsAsync(scene, new { metadataProviders = new[] { "nfo", "tmdb" }, episodeOrdering = "tmdb.aired" }))
            Assert.True(unchanged.IsSuccessStatusCode, await unchanged.Content.ReadAsStringAsync(Ct));
        using (var changed = await PutSettingsAsync(scene, new { metadataProviders = new[] { "tmdb", "nfo" }, episodeOrdering = "tmdb.aired" }))
            Assert.Equal((HttpStatusCode.BadRequest, "library.settings_invalid"), (changed.StatusCode, await ItemHost.CodeAsync(changed)));
        Assert.Equal((HttpStatusCode.BadRequest, "item.ordering_unavailable"),
            await scene.ProblemAsync(HttpMethod.Patch, $"/items/{scene.Quarry}", new { episodeOrdering = "tmdb.aired" }));

        var settings = (await scene.JsonAsync($"/libraries/{scene.Shows}"))["settings"]!;
        Assert.Equal(("""["nfo","tmdb"]""", "tmdb.aired"), (settings["MetadataProviders"]!.ToJsonString(), (string?)settings["EpisodeOrdering"]));
    }

    private static Task<HttpResponseMessage> PutSettingsAsync(TmdbNfoScene scene, object settings) =>
        scene.Host.SendAsync(HttpMethod.Put, $"/libraries/{scene.Shows}", new { name = "Shows", folders = new[] { scene.Host.Folder("shows") }, settings });
}
