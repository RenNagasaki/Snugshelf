using Snugshelf.Addons.Abstractions.Themes;

namespace Snugshelf.Addons.Video.Tests;

public sealed class TvThemesSourceTests
{
    private static Task<IReadOnlyList<ThemeCandidate>> Find(string contentKind, params (string Provider, string Id)[] ids) =>
        new TvThemesSource().FindAsync(
            new ThemeQuery(contentKind, "Dark", 2017, ids.ToDictionary(i => i.Provider, i => i.Id), "de"), TestContext.Current.CancellationToken);

    [Fact]
    public async Task A_series_with_a_tvdb_id_gets_one_candidate_without_language() =>
        Assert.Equal([new ThemeCandidate(new Uri("https://tvthemes.plexapp.com/334824.mp3"), null, "audio/mpeg")],
            await Find(ThemeContentKind.Series, ("tmdb", "70523"), ("tvdb", "334824")));

    [Theory]
    [InlineData("")]
    [InlineData("tt5753856")]
    [InlineData("../1")]
    [InlineData("1234567890123")]
    [InlineData("12\n")]
    public async Task An_id_that_is_no_number_of_at_most_12_digits_gets_none(string id) =>
        Assert.Empty(await Find(ThemeContentKind.Series, ("tvdb", id)));

    [Fact]
    public async Task A_movie_and_a_series_without_a_tvdb_id_get_none()
    {
        Assert.Empty(await Find(ThemeContentKind.Movie, ("tvdb", "334824")));
        Assert.Empty(await Find(ThemeContentKind.Series, ("tmdb", "70523")));
    }
}
