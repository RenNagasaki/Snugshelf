using System.Text;
using Snugshelf.Addons.Abstractions.Metadata;

namespace Snugshelf.Addons.Nfo.Tests;

public sealed class NfoReaderTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static Task<MetadataResult?> ReadAsync(string xml) => NfoReader.ReadAsync(new MemoryStream(Encoding.UTF8.GetBytes(xml)), Ct);

    [Fact]
    public async Task Movie_nfo_like_radarr_writes_it()
    {
        var record = await ReadAsync("""
            <?xml version="1.0" encoding="utf-8" standalone="yes"?>
            <movie>
              <title>The Matrix</title>
              <originaltitle>The Matrix</originaltitle>
              <sorttitle>Matrix</sorttitle>
              <ratings><rating name="imdb" max="10" default="true"><value>8.7</value><votes>1</votes></rating></ratings>
              <plot>A hacker learns the truth.</plot>
              <runtime>136</runtime>
              <mpaa>FSK 16</mpaa>
              <uniqueid type="tmdb" default="true">603</uniqueid>
              <uniqueid type="imdb">tt0133093</uniqueid>
              <genre>Action</genre>
              <genre>Science Fiction</genre>
              <tag>cyberpunk</tag>
              <set><name>The Matrix Collection</name></set>
              <premiered>1999-03-30</premiered>
              <director>Lana Wachowski</director>
              <credits>Lilly Wachowski</credits>
              <thumb aspect="poster">https://image.tmdb.org/t/p/original/poster.jpg</thumb>
              <fanart><thumb>https://image.tmdb.org/t/p/original/fanart.jpg</thumb></fanart>
              <actor><name>Keanu Reeves</name><role>Neo</role><order>0</order></actor>
              <actor><name>Carrie-Anne Moss</name><role>Trinity</role><order>1</order></actor>
            </movie>
            https://www.themoviedb.org/movie/603
            """);

        Assert.NotNull(record);
        Assert.Equal("The Matrix", record.Title);
        Assert.Equal("Matrix", record.SortTitle);
        Assert.Equal(87, record.Rating);
        Assert.Equal(TimeSpan.FromMinutes(136), record.Runtime);
        Assert.Equal("FSK 16", record.ContentRating);
        Assert.Equal(1999, record.Year);
        Assert.Equal(new DateOnly(1999, 3, 30), record.ReleaseDate);
        Assert.Equal("603", record.ExternalIds["tmdb"]);
        Assert.Equal("tt0133093", record.ExternalIds["imdb"]);
        Assert.Equal(["Action", "Science Fiction"], record.Genres);
        Assert.Equal(["cyberpunk"], record.Tags);
        Assert.Equal(new MetadataCollection("The Matrix Collection"), record.Collection);
        Assert.Equal(
        [
            new MetadataCredit("Keanu Reeves", "actor", "Neo", 0),
            new MetadataCredit("Carrie-Anne Moss", "actor", "Trinity", 1),
            new MetadataCredit("Lana Wachowski", "director", null, 2),
            new MetadataCredit("Lilly Wachowski", "writer", null, 3),
        ], record.Credits);
        Assert.Equal(
        [
            new MetadataImage("poster", url: new Uri("https://image.tmdb.org/t/p/original/poster.jpg")),
            new MetadataImage("backdrop", url: new Uri("https://image.tmdb.org/t/p/original/fanart.jpg")),
        ], record.Images);
    }

    [Fact]
    public async Task Legacy_id_is_imdb_for_movies_and_tvdb_for_shows()
    {
        var movie = await ReadAsync("<movie><title>X</title><id>tt0000001</id></movie>");
        var show = await ReadAsync("<tvshow><title>Y</title><id>81189</id><rating>9.5</rating></tvshow>");

        Assert.Equal("tt0000001", movie!.ExternalIds["imdb"]);
        Assert.Equal("81189", show!.ExternalIds["tvdb"]);
        Assert.Equal(95, show.Rating);
    }

    [Fact]
    public async Task Episode_nfo_carries_season_episode_and_thumb()
    {
        var episode = await ReadAsync("""
            <episodedetails><title>Pilot</title><season>1</season><episode>2</episode><aired>2008-01-20</aired>
            <thumb>http://example.org/still.jpg</thumb><uniqueid type="tvdb">349232</uniqueid></episodedetails>
            """);

        Assert.Equal((1, 2), (episode!.SeasonNumber, episode.EpisodeNumber));
        Assert.Equal(new MetadataImage("thumb", url: new Uri("http://example.org/still.jpg")), Assert.Single(episode.Images));
        Assert.Equal("349232", episode.ExternalIds["tvdb"]);
    }

    [Fact]
    public async Task Doctype_and_entities_are_refused()
    {
        // XXE: a DTD with an external entity must never be resolved.
        var record = await ReadAsync("""
            <?xml version="1.0"?>
            <!DOCTYPE movie [<!ENTITY xxe SYSTEM "file:///etc/passwd">]>
            <movie><title>&xxe;</title></movie>
            """);

        Assert.Null(record);
    }

    [Fact]
    public async Task Unknown_root_and_broken_xml_give_null()
    {
        Assert.Null(await ReadAsync("<musicvideo><title>X</title></musicvideo>"));
        Assert.Null(await ReadAsync("this is not xml"));
        Assert.Null(await ReadAsync("<movie><title>broken"));
    }

    [Fact]
    public async Task Only_http_thumbs_are_taken()
    {
        var record = await ReadAsync("<movie><thumb aspect=\"poster\">file:///etc/passwd</thumb><thumb aspect=\"poster\">ftp://x/y.jpg</thumb></movie>");

        Assert.Empty(record!.Images);
    }

    [Theory]
    [InlineData("<set tmdbcolid=\" 2344 \"><name>The Matrix Collection</name></set>", "The Matrix Collection", "2344")]
    [InlineData("<set> The Matrix Collection </set>", "The Matrix Collection", null)]
    [InlineData("<set tmdbcolid=\"\"><name>The Matrix Collection</name></set>", "The Matrix Collection", null)]
    [InlineData("<set tmdbcolid=\"2344\"><overview>No name</overview></set>", null, null)]
    [InlineData("<set tmdbcolid=\"2344\"/>", null, null)]
    public async Task A_set_is_a_collection_only_with_a_name(string set, string? name, string? key)
    {
        var record = await ReadAsync($"<movie>{set}</movie>");

        Assert.Equal(name is null ? null : new MetadataCollection(name, key), record!.Collection);
    }

    [Theory]
    [InlineData("movie", "", "poster")]
    [InlineData("tvshow", "", "poster")]
    [InlineData("season", "", "poster")]
    [InlineData("episodedetails", "", "thumb")]
    [InlineData("episodedetails", "aspect=\"\"", "thumb")]
    [InlineData("movie", "aspect=\" Poster \"", "poster")]
    [InlineData("movie", "aspect=\"landscape\"", "backdrop")]
    [InlineData("movie", "aspect=\"fanart\"", "backdrop")]
    [InlineData("movie", "aspect=\"clearlogo\"", "logo")]
    [InlineData("movie", "aspect=\"logo\"", "logo")]
    [InlineData("movie", "aspect=\"banner\"", null)]
    public async Task The_aspect_of_a_thumb_decides_the_image_kind(string root, string aspect, string? kind)
    {
        var record = await ReadAsync($"<{root}><thumb {aspect}> https://example.org/a.jpg </thumb></{root}>");

        Assert.Equal(kind is null ? [] : [new MetadataImage(kind, url: new Uri("https://example.org/a.jpg"))], record!.Images);
    }

    [Fact]
    public async Task Season_nfo_carries_its_number_title_and_date()
    {
        var season = await ReadAsync("<season><title>Winden</title><season>0</season><premiered>2017-12-01T00:00:00</premiered></season>");

        Assert.Equal(("Winden", 0, new DateOnly(2017, 12, 1), 2017), (season!.Title, season.SeasonNumber, season.ReleaseDate, season.Year));
        Assert.Null(season.EpisodeNumber);
    }

    [Fact]
    public async Task Actors_keep_their_tmdb_key_and_an_actor_without_a_name_is_dropped()
    {
        var record = await ReadAsync("""
            <movie>
              <actor><name>Keanu Reeves</name><tmdbid>6384</tmdbid><order>5</order><thumb>https://example.org/keanu.jpg</thumb></actor>
              <actor><name> </name><role>Nobody</role></actor>
              <actor><name>Hugo Weaving</name><order>x</order></actor>
              <director>Lana Wachowski</director>
              <director>lana wachowski</director>
            </movie>
            """);

        Assert.Equal(
        [
            new MetadataCredit("Keanu Reeves", "actor", null, 5, "6384"),
            new MetadataCredit("Hugo Weaving", "actor", null, 1),
            new MetadataCredit("Lana Wachowski", "director", null, 2),
        ], record!.Credits);
    }

    [Theory]
    [InlineData("<ratings><rating max=\"100\"><value>71</value></rating></ratings>", 71)]
    [InlineData("<ratings><rating max=\"0\"><value>7.1</value></rating></ratings>", 71)]
    [InlineData("<ratings><rating><value>1</value></rating><rating default=\"true\"><value>9</value></rating></ratings>", 90)]
    [InlineData("<ratings><rating><value>11</value></rating></ratings>", null)]
    [InlineData("<rating>0</rating>", 0)]
    [InlineData("<rating>10</rating>", 100)]
    [InlineData("<rating>-1</rating>", null)]
    [InlineData("<rating>good</rating>", null)]
    public async Task Ratings_become_percent_and_values_out_of_range_are_dropped(string xml, int? expected)
    {
        Assert.Equal(expected, (await ReadAsync($"<movie>{xml}</movie>"))!.Rating);
    }

    [Fact]
    public async Task Unusable_numbers_and_dates_are_left_out()
    {
        var record = await ReadAsync("<movie><title> </title><year>soon</year><runtime>0</runtime><premiered>1999-13-01</premiered><outline>Short.</outline></movie>");

        Assert.Equal((null, null, null, null, "Short."), (record!.Title, record.Year, record.Runtime, record.ReleaseDate, record.Summary));
    }

    [Fact]
    public async Task Missing_or_oversized_file_gives_null()
    {
        using var media = new MediaFolder();
        var fits = media.Add("fits.nfo", "<movie><title>Fits</title></movie>".PadRight(NfoReader.MaxBytes));
        var big = media.Add("big.nfo", "<movie><title>" + new string('x', NfoReader.MaxBytes) + "</title></movie>");

        Assert.Null(await NfoReader.TryReadAsync(media.PathOf("missing.nfo"), Ct));
        Assert.Null(await NfoReader.TryReadAsync(big, Ct));
        Assert.Equal("Fits", (await NfoReader.TryReadAsync(fits, Ct))!.Title);
    }
}
