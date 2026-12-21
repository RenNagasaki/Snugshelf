using System.Text;
using Snugshelf.Core.Entities;
using Snugshelf.Metadata.Providers;
using Snugshelf.Metadata.Providers.Nfo;

namespace Snugshelf.Metadata.Tests;

public sealed class NfoReaderTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static Task<MetadataRecord?> ReadAsync(string xml) => NfoReader.ReadAsync(new MemoryStream(Encoding.UTF8.GetBytes(xml)), Ct);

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
        Assert.Equal("The Matrix Collection", record.CollectionName);
        Assert.Equal(["Keanu Reeves", "Carrie-Anne Moss", "Lana Wachowski", "Lilly Wachowski"], record.Credits.Select(c => c.Name));
        Assert.Equal([CreditKind.Actor, CreditKind.Actor, CreditKind.Director, CreditKind.Writer], record.Credits.Select(c => c.Kind));
        Assert.Equal("Neo", record.Credits[0].Role);
        Assert.Equal([ImageKind.Poster, ImageKind.Backdrop], record.Images.Select(i => i.Kind));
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

        Assert.Equal((1, 2), (episode!.Season!.Value, episode.Episode!.Value));
        Assert.Equal(ImageKind.Thumb, Assert.Single(episode.Images).Kind);
        Assert.Equal("349232", episode.ExternalIds["tvdb"]);
    }

    [Fact]
    public async Task Doctype_and_entities_are_refused()
    {
        // XXE: Eine DTD mit externer Entität darf nie aufgelöst werden.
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

    [Fact]
    public async Task Missing_or_oversized_file_gives_null()
    {
        var folder = Directory.CreateTempSubdirectory("snugshelf-nfo");
        try
        {
            Assert.Null(await NfoReader.TryReadAsync(Path.Combine(folder.FullName, "missing.nfo"), Ct));
            var big = Path.Combine(folder.FullName, "big.nfo");
            await File.WriteAllTextAsync(big, "<movie><title>" + new string('x', NfoReader.MaxBytes) + "</title></movie>", Ct);
            Assert.Null(await NfoReader.TryReadAsync(big, Ct));
        }
        finally
        {
            folder.Delete(recursive: true);
        }
    }
}
