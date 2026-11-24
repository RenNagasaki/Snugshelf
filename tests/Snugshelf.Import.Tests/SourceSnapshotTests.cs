using Snugshelf.Core.Entities;
using Snugshelf.Core.Import;
using Snugshelf.Import.Matching;

namespace Snugshelf.Import.Tests;

/// <summary>Suchschlüssel (DATA_MODEL <c>ImportSourceItemKey</c>, D48) und <c>IdentityHash</c> des Quell-Abbilds (D40).</summary>
public class SourceSnapshotTests
{
    private static SourceSnapshot Episode(string? ordering, params (string, string)[] ids) => new(
        "2",
        ItemKind.Episode,
        ids.ToDictionary(i => i.Item1, i => i.Item2),
        new SourceEpisode(new Dictionary<string, string> { ["TVDB"] = "78874", ["tmdb"] = "1437" }, 1, 2, ordering),
        "/data/tv/firefly/s01e02.mkv");

    [Fact]
    public void Episode_keys_cover_own_ids_and_show_numbering_with_ordering()
    {
        var keys = Episode("tvdb.aired", ("tvdb", "297989")).SearchKeys();

        Assert.Equal(
            [new SearchKey("show-tmdb", "1437:1:2:tvdb.aired"), new SearchKey("show-tvdb", "78874:1:2:tvdb.aired"), new SearchKey("tvdb", "297989")],
            keys);
    }

    [Fact]
    public void Unmappable_ordering_gives_no_show_keys()
    {
        var keys = Episode(null, ("imdb", "tt0579539")).SearchKeys();

        Assert.Equal([new SearchKey("imdb", "tt0579539")], keys);
    }

    [Fact]
    public void Hash_ignores_id_order_but_sees_every_identity_change()
    {
        var a = new SourceSnapshot("1", ItemKind.Movie, new Dictionary<string, string> { ["tmdb"] = "603", ["imdb"] = "tt0133093" }, null, "/m/x.mkv");
        var b = a with { ExternalIds = new Dictionary<string, string> { ["imdb"] = "tt0133093", ["tmdb"] = "603" } };

        Assert.Equal(a.IdentityHash(), b.IdentityHash());
        Assert.NotEqual(a.IdentityHash(), (a with { SourcePath = "/m/y.mkv" }).IdentityHash());
        Assert.NotEqual(a.IdentityHash(), (a with { Kind = ItemKind.Show }).IdentityHash());
        Assert.NotEqual(a.IdentityHash(), (a with { SourceLibraryKey = "2" }).IdentityHash());
        Assert.NotEqual(Episode("tvdb.aired").IdentityHash(), Episode("tvdb.dvd").IdentityHash());
        Assert.NotEqual(Episode("tvdb.aired").IdentityHash(), Episode(null).IdentityHash());
    }

    [Fact]
    public void From_source_item_stores_the_comparison_key_of_the_path()
    {
        var item = new SourceItem("1:plex://movie/a", "1", ItemKind.Movie, new Dictionary<string, string>(), null,
            @"D:\Filme\X.mkv", "X", 1999, null, AddedAtReliable: false);

        Assert.Equal("D:/FILME/X.MKV", SourceSnapshot.From(item, SourcePlatform.Windows).SourcePath);
    }
}
