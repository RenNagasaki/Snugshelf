using Microsoft.EntityFrameworkCore;
using Snugshelf.Core.Data;
using Snugshelf.Core.Entities;
using Snugshelf.IntegrationTests.Database;
using Snugshelf.IntegrationTests.Postgres;
using Snugshelf.Metadata.Refresh;

namespace Snugshelf.IntegrationTests.Addons.TmdbNfoUnavailable;

/// <summary>A file moved while <c>snugshelf.tmdb</c> is off joins its title through the TMDB id in its NFO file. Both databases.</summary>
public sealed class TmdbOffMoveTests(PostgresFixture postgres)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task A_moved_movie_keeps_its_history_and_its_tmdb_values_through_its_nfo_id(DatabaseKind kind)
    {
        await using var scene = await TmdbNfoScene.StartAsync(kind, postgres);
        var before = await scene.RowsAsync();
        await scene.RestartAsync(tmdb: false, nfo: true, () =>
        {
            Directory.Delete(Path.Combine(scene.MoviesRoot, "Heat (1995)"), recursive: true);
            scene.WriteMovie("Heat Remastered (1995)", SceneSources.HeatNfo);
            scene.Clock.Advance(TimeSpan.FromMinutes(5));
        });

        Assert.Equal(1, await scene.ScanAsync(scene.Movies));

        await using (var db = await scene.Host.ContextAsync())
        {
            Assert.Equal(new[] { scene.Matrix, scene.Dune, scene.Heat, scene.Cabin, scene.HomeVideo, scene.Ronin }.Order(),
                (await db.Items.Where(i => i.LibraryId == scene.Movies).Select(i => i.Id).ToListAsync(Ct)).Order());
            Assert.Null(await db.Items.Where(i => i.Id == scene.Heat).Select(i => i.RemovedAt).SingleAsync(Ct));
            Assert.Contains(Path.Combine(scene.MoviesRoot, "Heat Remastered (1995)", "Heat Remastered (1995).mkv"),
                await (from file in db.MediaFiles
                       join version in db.MediaVersions on file.MediaVersionId equals version.Id
                       where version.ItemId == scene.Heat
                       select file.Path).ToListAsync(Ct));
        }
        var changes = (await scene.RowsAsync()).ChangesSince(before);
        Assert.DoesNotContain(changes, c => !IsFileRow(c));
        var item = await scene.JsonAsync($"/items/{scene.Heat}", scene.Reader);
        Assert.Equal((true, 80, "tmdb:949"), ((bool)item["userState"]!["watched"]!, (int)item["userState"]!["rating"]!, (string)item["catalogueId"]!));
        Assert.Single(await scene.Host.NoticesAsync(MetadataRefresher.ReactivatedNotice));
    }

    /// <summary>The move replaces the file and its version; every other table keeps its rows.</summary>
    private static bool IsFileRow(string change) =>
        new[] { nameof(MediaVersion), nameof(MediaFile) }.Any(t => change.TrimStart('-', '+', ' ').StartsWith(t + " ", StringComparison.Ordinal));
}
