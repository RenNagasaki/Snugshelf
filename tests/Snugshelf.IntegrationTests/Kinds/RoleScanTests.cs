using Microsoft.EntityFrameworkCore;
using Snugshelf.Core.Data;
using Snugshelf.Core.Entities;
using Snugshelf.Data;
using Snugshelf.IntegrationTests.Database;
using Snugshelf.IntegrationTests.Postgres;
using Snugshelf.IntegrationTests.Scanning;
using static Snugshelf.IntegrationTests.Kinds.TestLibraryTypes;

namespace Snugshelf.IntegrationTests.Kinds;

/// <summary>
/// The scanner over the test library types (D165): the hierarchy comes from the type's parser with its own kinds, the clip
/// tag pass and the library default rating run because <c>testschnipsel</c> has a <c>filler-capable</c> kind. Both providers.
/// </summary>
public sealed class RoleScanTests(PostgresFixture postgres)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static async Task<List<(string Tag, ClipTagSource Source)>> TagsAsync(SnugshelfDbContext db, Guid itemId) =>
        [.. (await db.ClipTags.AsNoTracking().Where(t => t.ItemId == itemId).ToListAsync(Ct))
            .OrderBy(t => t.Tag, StringComparer.Ordinal).Select(t => (t.Tag, t.Source))];

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task A_testschnipsel_scan_creates_schnipsel_with_folder_tags_and_the_default_rating(DatabaseKind kind)
    {
        await using var h = await KindsScanHost.StartAsync(kind, postgres);
        var root = h.Folder("schnipsel");
        ScanHarness.Write(root, "ads/xmas/spot.mkv");
        ScanHarness.Write(root, "idents/logo.mp4");
        ScanHarness.Write(root, "root.mkv");
        var library = await h.CreateLibraryAsync(Schnipsel, root, """{"DefaultAgeRating":16}""");

        await h.ScanAsync(library.Id);

        await using var db = await h.ContextAsync();
        var items = await db.Items.AsNoTracking().Where(i => i.LibraryId == library.Id).OrderBy(i => i.Title).ToListAsync(Ct);
        Assert.Equal([("logo", SchnipselKind, (Guid?)null, (int?)16), ("root", SchnipselKind, null, 16), ("spot", SchnipselKind, null, 16)],
            items.Select(i => (i.Title, i.Kind, i.ParentId, i.EffectiveAgeRating)));
        Assert.Equal([("ads", ClipTagSource.Folder), ("xmas", ClipTagSource.Folder)], await TagsAsync(db, items[2].Id));
        Assert.Equal([("idents", ClipTagSource.Folder)], await TagsAsync(db, items[0].Id));
        Assert.Empty(await TagsAsync(db, items[1].Id));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Testfilms_and_testserien_scans_build_the_hierarchy_with_their_own_kinds_and_no_clip_tags(DatabaseKind kind)
    {
        await using var h = await KindsScanHost.StartAsync(kind, postgres);
        var filme = h.Folder("filme");
        var serien = h.Folder("serien");
        ScanHarness.Write(filme, "ads/Arrival (2016)/Arrival (2016).mkv");
        ScanHarness.Write(serien, "Dark (2017)/Season 01/Dark - S01E01 - Secrets.mkv");
        ScanHarness.Write(serien, "Dark (2017)/Season 01/Dark - S01E02 - Lies.mkv");
        var films = await h.CreateLibraryAsync(Films, filme);
        var shows = await h.CreateLibraryAsync(Serien, serien);

        await h.ScanAsync(films.Id);
        await h.ScanAsync(shows.Id);

        await using var db = await h.ContextAsync();
        var film = await db.Items.AsNoTracking().SingleAsync(i => i.LibraryId == films.Id, Ct);
        Assert.Equal(("Arrival", Film, (int?)2016), (film.Title, film.Kind, film.Year));
        var tree = await db.Items.AsNoTracking().Where(i => i.LibraryId == shows.Id).ToListAsync(Ct);
        var serie = Assert.Single(tree, i => i.ParentId == null);
        var staffel = Assert.Single(tree, i => i.ParentId == serie.Id);
        Assert.Equal((TestLibraryTypes.Serie, Staffel, (int?)1), (serie.Kind, staffel.Kind, staffel.IndexNumber));
        Assert.Equal([(Folge, (int?)1), (Folge, 2)],
            tree.Where(i => i.ParentId == staffel.Id).OrderBy(i => i.IndexNumber).Select(i => (i.Kind, i.IndexNumber)));
        Assert.False(await db.ClipTags.AnyAsync(Ct));
    }
}
