using Snugshelf.Addons.Abstractions.Metadata;

namespace Snugshelf.Addons.Nfo.Tests;

public sealed class NfoMetadataProviderTests : IDisposable
{
    private readonly MediaFolder _media = new();
    private readonly NfoMetadataProvider _provider = new();

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public void Dispose() => _media.Dispose();

    [Fact]
    public async Task A_movie_takes_the_nfo_of_its_file_before_movie_nfo()
    {
        var file = _media.Add("Alien (1979)/Alien.mkv");
        _media.Add("Alien (1979)/movie.nfo", "<movie><title>Folder</title></movie>");
        Assert.Equal("Folder", (await GetAsync("movie", files: [file]))!.Title);

        _media.Add("Alien (1979)/Alien.nfo", "<movie><title>File</title></movie>");
        Assert.Equal("File", (await GetAsync("movie", files: [file]))!.Title);
    }

    [Fact]
    public async Task An_unreadable_file_nfo_falls_back_to_movie_nfo()
    {
        var file = _media.Add("Alien/Alien.mkv");
        _media.Add("Alien/Alien.nfo", "https://www.themoviedb.org/movie/348");
        _media.Add("Alien/movie.nfo", "<movie><title>Folder</title></movie>");

        Assert.Equal("Folder", (await GetAsync("movie", files: [file]))!.Title);
    }

    [Fact]
    public async Task Movie_images_are_the_first_name_per_kind_and_come_before_the_urls_of_the_nfo()
    {
        var file = _media.Add("Alien/Alien.mkv");
        _media.Add("Alien/Alien.nfo", """
            <movie><thumb aspect="poster">https://example.org/p.jpg</thumb><fanart><thumb>https://example.org/f.jpg</thumb></fanart></movie>
            """);
        _media.Add("Alien/cover.jpg");
        var poster = _media.Add("Alien/Alien-poster.png");
        var backdrop = _media.Add("Alien/backdrop.webp");
        var logo = _media.Add("Alien/logo.jpeg");

        Assert.Equal(
        [
            new MetadataImage("poster", localPath: poster),
            new MetadataImage("backdrop", localPath: backdrop),
            new MetadataImage("logo", localPath: logo),
            new MetadataImage("poster", url: new Uri("https://example.org/p.jpg")),
            new MetadataImage("backdrop", url: new Uri("https://example.org/f.jpg")),
        ], (await GetAsync("movie", files: [file]))!.Images);
    }

    [Fact]
    public async Task A_show_reads_tvshow_nfo_and_the_images_of_its_folder()
    {
        _media.Add("Dark/tvshow.nfo", "<tvshow><title>Dark</title><uniqueid type=\"tmdb\">70523</uniqueid></tvshow>");
        var poster = _media.Add("Dark/folder.jpg");
        var backdrop = _media.Add("Dark/fanart.jpg");
        var logo = _media.Add("Dark/clearlogo.png");

        var show = await GetAsync("show", folders: [_media.PathOf("Dark")]);

        Assert.Equal("Dark", show!.Title);
        Assert.Equal(new Dictionary<string, string> { ["tmdb"] = "70523" }, show.ExternalIds);
        Assert.Equal(
        [
            new MetadataImage("poster", localPath: poster),
            new MetadataImage("backdrop", localPath: backdrop),
            new MetadataImage("logo", localPath: logo),
        ], show.Images);
    }

    [Fact]
    public async Task An_episode_takes_its_thumb_before_an_image_of_the_same_name_and_the_url()
    {
        var file = _media.Add("Dark/Season 01/Dark S01E02.mkv");
        _media.Add("Dark/Season 01/Dark S01E02.nfo",
            "<episodedetails><title>Lies</title><season>1</season><episode>2</episode><thumb>https://example.org/still.jpg</thumb></episodedetails>");
        var sameName = _media.Add("Dark/Season 01/Dark S01E02.jpg");
        var url = new MetadataImage("thumb", url: new Uri("https://example.org/still.jpg"));

        var episode = await GetAsync("episode", files: [file]);
        Assert.Equal(("Lies", 1, 2), (episode!.Title, episode.SeasonNumber, episode.EpisodeNumber));
        Assert.Equal([new MetadataImage("thumb", localPath: sameName), url], episode.Images);

        var thumb = _media.Add("Dark/Season 01/Dark S01E02-thumb.jpg");
        Assert.Equal([new MetadataImage("thumb", localPath: thumb), url], (await GetAsync("episode", files: [file]))!.Images);
    }

    [Fact]
    public async Task A_season_reads_season_nfo_and_puts_the_poster_of_the_show_folder_first()
    {
        _media.Add("Dark/Season 01/season.nfo", """
            <season><title>Winden</title><plot>Two children vanish.</plot><season>1</season>
            <thumb aspect="poster">https://example.org/s1.jpg</thumb></season>
            """);
        var inSeason = _media.Add("Dark/Season 01/poster.jpg");
        var inShow = _media.Add("Dark/season01-poster.jpg");

        var season = await SeasonAsync(1, _media.PathOf("Dark"), _media.PathOf("Dark", "Season 01"));

        Assert.Equal(("Winden", "Two children vanish.", 1), (season!.Title, season.Summary, season.SeasonNumber));
        Assert.Equal(
        [
            new MetadataImage("poster", localPath: inShow),
            new MetadataImage("poster", localPath: inSeason),
            new MetadataImage("poster", url: new Uri("https://example.org/s1.jpg")),
        ], season.Images);
    }

    [Theory]
    [InlineData(0, "season-specials-poster.jpg")]
    [InlineData(7, "season07-poster.jpg")]
    [InlineData(12, "season12-poster.jpg")]
    [InlineData(2024, "season2024-poster.jpg")]
    public async Task The_season_number_names_the_poster_in_the_show_folder(int number, string name)
    {
        foreach (var file in new[] { "season-specials-poster.jpg", "season07-poster.jpg", "season12-poster.jpg", "season2024-poster.jpg", "season00-poster.jpg", "season7-poster.jpg" })
            _media.Add("Dark/" + file);

        var season = await SeasonAsync(number, _media.PathOf("Dark"));

        Assert.Equal([new MetadataImage("poster", localPath: _media.PathOf("Dark", name))], season!.Images);
    }

    [Fact]
    public async Task Episodes_in_the_show_folder_never_make_the_poster_of_the_show_a_season_poster()
    {
        _media.Add("Dark/poster.jpg");
        _media.Add("Dark/season.nfo", "<season><title>Winden</title></season>");

        var season = await SeasonAsync(1, _media.PathOf("Dark"), _media.PathOf("Dark"));

        Assert.Equal("Winden", season!.Title);
        Assert.Empty(season.Images);
    }

    [Fact]
    public async Task Without_a_season_folder_season_nfo_is_not_searched()
    {
        _media.Add("Dark/season.nfo", "<season><title>Winden</title></season>");

        var season = await SeasonAsync(1, _media.PathOf("Dark"));

        Assert.Null(season!.Title);
        Assert.Empty(season.Images);
    }

    [Fact]
    public async Task Files_without_nfo_and_images_give_an_empty_result()
    {
        var file = _media.Add("Alien/Alien.mkv");

        foreach (var result in new[]
        {
            await GetAsync("movie", files: [file]), await GetAsync("episode", files: [file]),
            await GetAsync("show", folders: [_media.PathOf("Alien")]), await GetAsync("show", folders: [_media.PathOf("gone")]),
        })
        {
            Assert.Null(result!.Title);
            Assert.Null(result.Collection);
            Assert.Empty(result.ExternalIds);
            Assert.Empty(result.Images);
        }
    }

    [Fact]
    public async Task Without_a_file_or_folder_and_for_a_foreign_kind_there_is_no_result()
    {
        var file = _media.Add("Alien/Alien.mkv");

        Assert.Null(await GetAsync("movie", folders: [_media.PathOf("Alien")]));
        Assert.Null(await GetAsync("episode"));
        Assert.Null(await GetAsync("show", files: [file]));
        Assert.Null(await GetAsync("season", files: [file], folders: [_media.PathOf("Alien")]));
        Assert.Null(await GetAsync("clip", files: [file], folders: [_media.PathOf("Alien")]));
        Assert.Null(await SeasonAsync(1));
    }

    [Fact]
    public async Task It_never_matches_by_title()
    {
        var file = _media.Add("Alien/Alien.mkv");
        _media.Add("Alien/Alien.nfo", "<movie><title>Alien</title><tmdbid>348</tmdbid></movie>");

        Assert.Null(await _provider.MatchAsync(Query("movie", [file], []), Ct));
    }

    private Task<MetadataResult?> GetAsync(string kind, IReadOnlyList<string>? files = null, IReadOnlyList<string>? folders = null) =>
        _provider.GetAsync(Query(kind, files ?? [], folders ?? []), Ct);

    private Task<MetadataResult?> SeasonAsync(int number, params string[] folders) =>
        _provider.GetSeasonFromFilesAsync(Query("season", [], folders), number, Ct);

    private static MetadataQuery Query(string kind, IReadOnlyList<string> files, IReadOnlyList<string> folders) =>
        new() { Kind = kind, Title = "Title", Language = "de-DE", RatingCountry = "DE", Files = files, Folders = folders };
}
