using Microsoft.EntityFrameworkCore;
using Snugshelf.Core.Data;
using Snugshelf.Core.Entities;
using Snugshelf.IntegrationTests.Database;
using Snugshelf.IntegrationTests.Postgres;
using Snugshelf.Metadata.Refresh;

namespace Snugshelf.IntegrationTests.Addons.TmdbNfoUnavailable;

/// <summary><c>snugshelf.nfo</c> off at the start: TMDB fills in, nothing gets empty, locked fields and the added date hold. Both databases.</summary>
public sealed class NfoOffTests(PostgresFixture postgres)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task A_tmdb_refresh_works_no_stored_value_gets_empty_and_locked_fields_stay(DatabaseKind kind)
    {
        await using var scene = await TmdbNfoScene.StartAsync(kind, postgres);
        using (var locked = await scene.Host.SendAsync(HttpMethod.Patch, $"/items/{scene.Harbor}", new { title = "Our Harbor", summary = "Our words." }))
            Assert.True(locked.IsSuccessStatusCode, await locked.Content.ReadAsStringAsync(Ct));
        await scene.RefreshAllAsync();
        var before = await scene.RowsAsync();
        await scene.RestartAsync(tmdb: true, nfo: false);

        Assert.Equal(["tmdb"], (await scene.JsonAsync("/metadata-providers"))["providers"]!.AsArray().Select(p => (string)p!["id"]!));
        foreach (var library in new[] { scene.Movies, scene.Shows, scene.Series })
            Assert.Equal(0, (await scene.RefreshAsync(library)).GetProperty(MetadataRefreshJobHandler.NoProviderResult).GetInt64());

        var after = await scene.RowsAsync();
        Assert.Empty(after.EmptiedSince(before));
        var changes = after.ChangesSince(before);
        Assert.DoesNotContain(changes, c => c.StartsWith("- ", StringComparison.Ordinal));
        Assert.Contains($"Item {scene.Matrix}.Title: \"The Matrix NFO\" -> \"The Matrix\"", changes);
        Assert.Contains($"Item {scene.Arrival}.Title: \"Arrival NFO\" -> \"Arrival\"", changes);
        Assert.DoesNotContain(changes, c => c.StartsWith($"Item {scene.Harbor}.", StringComparison.Ordinal) || c.StartsWith($"Item {scene.Cabin}.", StringComparison.Ordinal));
        await using var db = await scene.Host.ContextAsync();
        var harbor = await db.Items.AsNoTracking().SingleAsync(i => i.Id == scene.Harbor, Ct);
        Assert.Equal(("Our Harbor", "Our words."), (harbor.Title, harbor.Summary));
        Assert.Empty(await scene.MissingImageFilesAsync());
        Assert.Contains(scene.TmdbCalls, c => c.StartsWith("/3/movie/603?", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData(DatabaseKind.Postgres, true)]
    [InlineData(DatabaseKind.Postgres, false)]
    [InlineData(DatabaseKind.Sqlite, true)]
    [InlineData(DatabaseKind.Sqlite, false)]
    public async Task A_title_identified_by_its_nfo_file_keeps_its_ids_when_the_search_finds_a_namesake(DatabaseKind kind, bool restarted)
    {
        await using var scene = await TmdbNfoScene.StartAsync(kind, postgres);
        Assert.Equal(["imdb:tt0113277", "tmdb:949"], await IdsAsync(scene, scene.Heat));
        AnswerWithNamesake(scene);
        if (restarted)
            await scene.RestartAsync(tmdb: true, nfo: false);
        else
            await scene.SetEnabledAsync(AddonFixtures.NfoId, false);

        await scene.RefreshAsync(scene.Movies);

        Assert.Equal(["imdb:tt0113277", "tmdb:949"], await IdsAsync(scene, scene.Heat));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task A_title_matched_by_a_search_is_still_searched_again_when_its_name_changed(DatabaseKind kind)
    {
        await using var scene = await TmdbNfoScene.StartAsync(kind, postgres);
        await using (var db = await scene.Host.ContextAsync())
            await db.Items.Where(i => i.Id == scene.Heat).ExecuteUpdateAsync(u => u.SetProperty(i => i.MatchKey, "Heatt|1995"), Ct);
        AnswerWithNamesake(scene);
        await scene.RestartAsync(tmdb: true, nfo: false);

        await scene.RefreshAsync(scene.Movies);

        Assert.Equal(["tmdb:9999"], await IdsAsync(scene, scene.Heat));
    }

    private static void AnswerWithNamesake(TmdbNfoScene scene) =>
        scene.Web.Json("/3/search/movie", """{"results": [{"id": 9999, "title": "Heat", "original_title": "Heat", "original_language": "en", "release_date": "1995-01-01"}]}""")
            .Json("/3/movie/9999", """{"id": 9999, "title": "Heat", "original_title": "Heat", "overview": "Another film.", "release_date": "1995-01-01", "original_language": "en", "genres": []}""");

    private static async Task<List<string>> IdsAsync(TmdbNfoScene scene, Guid item)
    {
        await using var db = await scene.Host.ContextAsync();
        return await db.ExternalIds.Where(e => e.ItemId == item).OrderBy(e => e.Provider).Select(e => e.Provider + ":" + e.Value).ToListAsync(Ct);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task The_scanner_still_sets_the_added_date_from_the_nfo_file(DatabaseKind kind)
    {
        await using var scene = await TmdbNfoScene.StartAsync(kind, postgres);
        await scene.RestartAsync(tmdb: true, nfo: false);
        scene.WriteMovie("Late Arrival (2004)", "<movie><title>Not read</title><dateadded>2020-02-03 04:05:06</dateadded></movie>");

        await scene.ScanAsync(scene.Movies);

        await using var db = await scene.Host.ContextAsync();
        var added = await db.Items.AsNoTracking().Where(i => i.LibraryId == scene.Movies && (i.Title == "Late Arrival" || i.Id == scene.Heat)).OrderBy(i => i.AddedAt).ToListAsync(Ct);
        Assert.Equal(
            [
                ("Late Arrival", new DateTimeOffset(2020, 2, 3, 4, 5, 6, TimeSpan.Zero), AddedAtSource.Provider, AddonFixtures.NfoId),
                ("Heat", new DateTimeOffset(2021, 5, 6, 7, 8, 9, TimeSpan.Zero), AddedAtSource.Provider, AddonFixtures.NfoId),
            ],
            added.Select(i => (i.Title, i.AddedAt, i.AddedAtSource, i.AddedAtProvider)));
    }
}
