using Snugshelf.Core.Import;
using Snugshelf.Import.Runs;

namespace Snugshelf.Import.Tests.Runs;

public class SourceItemDuplicatesTests
{
    private static readonly DateTimeOffset T0 = new(2026, 12, 19, 0, 0, 0, TimeSpan.Zero);

    private static SourceItem Movie(string key, string path, DateTimeOffset? addedAt, bool reliable = true, params (string Provider, string Value)[] ids) =>
        new(key, "1", ImportItemKind.Movie, ids.ToDictionary(i => i.Provider, i => i.Value), null, path, "Film " + path, 1999, addedAt, reliable);

    [Fact]
    public void Items_with_different_keys_stay_as_they_are_in_their_order()
    {
        var a = Movie("b", "/b.mkv", T0, true, ("tmdb", "1"));
        var b = Movie("a", "/a.mkv", T0, true, ("tmdb", "2"));

        Assert.Equal([a, b], SourceItemDuplicates.Merge([a, b]));
    }

    [Fact]
    public void Copies_under_one_key_become_the_newest_copy_with_the_earliest_added_at_and_all_ids()
    {
        var older = Movie("k", "/4k/m.mkv", T0.AddYears(-5), false, ("tmdb", "603"), ("imdb", "tt0133093"));
        var newer = Movie("k", "/hd/m.mkv", T0.AddYears(-1), true, ("tmdb", "603"));

        var merged = Assert.Single(SourceItemDuplicates.Merge([older, newer]));

        Assert.Equal(("/hd/m.mkv", T0.AddYears(-5), false), (merged.Path, merged.AddedAt, merged.AddedAtReliable));
        Assert.Equal(["imdb=tt0133093", "tmdb=603"], merged.ExternalIds.Select(i => i.Key + "=" + i.Value).Order());
    }

    [Fact]
    public void On_a_different_id_for_one_provider_the_newest_copy_wins()
    {
        var older = Movie("k", "/a.mkv", T0.AddYears(-5), true, ("tvdb", "1"));
        var newer = Movie("k", "/b.mkv", T0, true, ("tvdb", "2"));

        Assert.Equal("2", Assert.Single(SourceItemDuplicates.Merge([older, newer])).ExternalIds["tvdb"]);
    }

    [Fact]
    public void A_copy_without_added_at_never_wins_and_never_clears_the_date()
    {
        var undated = Movie("k", "/a.mkv", null);
        var dated = Movie("k", "/b.mkv", T0);

        var merged = Assert.Single(SourceItemDuplicates.Merge([undated, dated]));

        Assert.Equal(("/b.mkv", (DateTimeOffset?)T0), (merged.Path, merged.AddedAt));
    }

    [Fact]
    public void Copies_without_any_date_merge_the_same_way_in_every_order()
    {
        var a = Movie("k", "/a.mkv", null);
        var b = Movie("k", "/b.mkv", null);

        var first = Assert.Single(SourceItemDuplicates.Merge([a, b]));
        var second = Assert.Single(SourceItemDuplicates.Merge([b, a]));

        Assert.Equal(("/a.mkv", (DateTimeOffset?)null), (first.Path, first.AddedAt));
        Assert.Equal(first.Path, second.Path);
    }
}
