using Microsoft.EntityFrameworkCore;
using Snugshelf.Core.Data;
using Snugshelf.Core.Entities;
using Snugshelf.Core.Requests;
using Snugshelf.Data;
using Snugshelf.Data.Requests;
using Snugshelf.IntegrationTests.Database;
using Snugshelf.IntegrationTests.Postgres;

namespace Snugshelf.IntegrationTests.Requests;

/// <summary>
/// Held titles as Discover and the request flow read them (D148): quality derived from the request targets at read time,
/// the age cutoff, the TVDB fallback and id lists beyond the SQLite variable limit, on both providers.
/// </summary>
public sealed class ArrLibraryQueriesTests(PostgresFixture postgres)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static DateTimeOffset Now => RequestRig.Start;

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Quality_follows_the_current_targets_without_a_new_sync(DatabaseKind kind)
    {
        await using var rig = await RequestRig.StartAsync(kind, postgres);
        var (radarr, _) = await rig.RadarrAsync();
        var uhd = await rig.TargetAsync(radarr, new { name = "UHD", is4K = true, isDefault = true, qualityProfileId = 9, rootFolderPath = "/movies" });
        await SeedAsync(rig, Row(radarr, 31, DiscoverKind.Movie, "603", profile: 9), Row(radarr, 32, DiscoverKind.Movie, "550", profile: 6));

        await using (var db = await rig.Running.ContextAsync())
        {
            var held = await ArrLibraryQueries.HeldAsync(db, [(DiscoverKind.Movie, "603"), (DiscoverKind.Movie, "550")], Now, Ct);
            Assert.Equal([new HeldTitle(true, radarr, 31, null)], held[(DiscoverKind.Movie, "603")]);
            Assert.Equal([new HeldTitle(false, radarr, 32, null)], held[(DiscoverKind.Movie, "550")]);

            await db.ArrRequestTargets.Where(t => t.Id == uhd).ExecuteUpdateAsync(s => s.SetProperty(t => t.QualityProfileId, 6), Ct);
        }

        await using (var db = await rig.Running.ContextAsync())
        {
            var held = await ArrLibraryQueries.HeldAsync(db, [(DiscoverKind.Movie, "603"), (DiscoverKind.Movie, "550")], Now, Ct);
            Assert.Equal([new HeldTitle(false, radarr, 31, null)], held[(DiscoverKind.Movie, "603")]);
            Assert.Equal([new HeldTitle(true, radarr, 32, null)], held[(DiscoverKind.Movie, "550")]);
        }
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Old_rows_and_rows_of_instances_without_targets_are_left_out(DatabaseKind kind)
    {
        await using var rig = await RequestRig.StartAsync(kind, postgres);
        var (radarr, _) = await rig.RadarrAsync();
        var bare = await rig.InstanceAsync(ArrKind.Radarr, "bare.test");
        await SeedAsync(rig,
            Row(radarr, 31, DiscoverKind.Movie, "603", syncedAt: Now - TimeSpan.FromHours(23)),
            Row(radarr, 32, DiscoverKind.Movie, "550", syncedAt: Now - TimeSpan.FromHours(25)),
            Row(bare, 33, DiscoverKind.Movie, "550"));

        await using var db = await rig.Running.ContextAsync();
        var held = await ArrLibraryQueries.HeldAsync(db, [(DiscoverKind.Movie, "603"), (DiscoverKind.Movie, "550")], Now, Ct);

        Assert.Equal([(DiscoverKind.Movie, "603")], held.Keys);
        Assert.Empty(await ArrLibraryQueries.HeldForTitleAsync(db, DiscoverKind.Movie, "550", null, Now, Ct));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task A_show_without_tmdb_id_is_found_by_tvdb_id_for_one_title_only(DatabaseKind kind)
    {
        await using var rig = await RequestRig.StartAsync(kind, postgres);
        var (sonarr, _) = await rig.SonarrAsync();
        await SeedAsync(rig, Row(sonarr, 41, DiscoverKind.Show, null, tvdbId: "121361", profile: 4, seasons: [1, 2]));

        await using var db = await rig.Running.ContextAsync();

        var found = Assert.Single(await ArrLibraryQueries.HeldForTitleAsync(db, DiscoverKind.Show, "1399", "121361", Now, Ct));
        Assert.Equal((false, sonarr, 41), (found.Is4K, found.InstanceId, found.EntryId));
        Assert.Equal([1, 2], found.Seasons);
        Assert.Empty(await ArrLibraryQueries.HeldForTitleAsync(db, DiscoverKind.Show, "1399", null, Now, Ct));
        Assert.Empty(await ArrLibraryQueries.HeldAsync(db, [(DiscoverKind.Show, "1399")], Now, Ct));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Long_id_lists_are_read_in_blocks(DatabaseKind kind)
    {
        await using var rig = await RequestRig.StartAsync(kind, postgres);
        var (radarr, _) = await rig.RadarrAsync();
        await SeedAsync(rig, [.. Enumerable.Range(1, 1200).Select(i => Row(radarr, i, DiscoverKind.Movie, $"{100000 + i}"))]);
        var keys = Enumerable.Range(1, 1200).Select(i => (DiscoverKind.Movie, $"{100000 + i}")).ToList();

        await using var db = await rig.Running.ContextAsync();
        var held = await ArrLibraryQueries.HeldAsync(db, keys, Now, Ct);

        Assert.Equal(1200, held.Count);
        Assert.Equal([new HeldTitle(false, radarr, 1200, null)], held[(DiscoverKind.Movie, "101200")]);
    }

    private static ArrLibraryEntry Row(
        Guid instance, int entryId, DiscoverKind kind, string? tmdbId, int profile = 6, string? tvdbId = null, List<int>? seasons = null,
        DateTimeOffset? syncedAt = null) => new()
        {
            ArrInstanceId = instance,
            EntryId = entryId,
            Kind = kind,
            TmdbId = tmdbId,
            TvdbId = tvdbId,
            QualityProfileId = profile,
            HeldSeasons = seasons,
            SyncedAt = syncedAt ?? Now,
        };

    private static async Task SeedAsync(RequestRig rig, params ArrLibraryEntry[] rows)
    {
        await using var db = await rig.Running.ContextAsync();
        db.ArrLibraryEntries.AddRange(rows);
        await db.SaveChangesAsync(Ct);
    }
}
