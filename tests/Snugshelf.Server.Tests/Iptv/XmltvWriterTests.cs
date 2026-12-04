using System.Text;
using System.Xml.Linq;
using Microsoft.AspNetCore.Http;
using Snugshelf.Server.Iptv;

namespace Snugshelf.Server.Tests.Iptv;

public sealed class XmltvWriterTests
{
    private const string Key = "snk1_AAAAAAAAAAAAAAAAAAAAb-_9zzzzzzzzzzzzzzzzzzz";
    private static readonly IptvUrls Urls = new("https", new HostString("tv.example.org"), "/media", Key);
    private static readonly Guid MoviesId = Guid.Parse("11111111-0000-0000-0000-000000000001");
    private static readonly Guid NewsId = Guid.Parse("22222222-0000-0000-0000-000000000002");
    private static readonly IptvChannel Movies = new(MoviesId, 1, "Movies", "0a1b2c");
    private static readonly IptvChannel News = new(NewsId, 2, "News & \"More\"", null);
    private static readonly DateTimeOffset Evening = new(2026, 12, 4, 18, 30, 0, TimeSpan.Zero);

    [Fact]
    public async Task Writes_utf8_without_bom_with_the_generator_and_channels_in_number_order()
    {
        var bytes = await WriteAsync([News, Movies], []);

        Assert.NotEqual(0xEF, bytes[0]);
        var document = XDocument.Parse(Encoding.UTF8.GetString(bytes));
        Assert.Equal("utf-8", document.Declaration?.Encoding);
        Assert.Equal(
            "<tv generator-info-name=\"Snugshelf\">"
            + "<channel id=\"11111111000000000000000000000001\"><display-name>Movies</display-name><display-name>1</display-name>"
            + "<icon src=\"https://tv.example.org/media/api/v1/iptv/channels/11111111-0000-0000-0000-000000000001/logo?api_key=" + Key + "&amp;v=0a1b2c\" /></channel>"
            + "<channel id=\"22222222000000000000000000000002\"><display-name>News &amp; \"More\"</display-name><display-name>2</display-name></channel>"
            + "</tv>",
            document.Root!.ToString(SaveOptions.DisableFormatting));
    }

    [Fact]
    public async Task Writes_movie_episode_and_item_less_programmes_ordered_by_channel_number_then_start()
    {
        var movie = new IptvProgramme(NewsId, 10, "The Movie", Evening, Evening.AddHours(2), null, "A film.",
            IptvCategory.Movie, null, null, 2010);
        var episode = new IptvProgramme(MoviesId, 11, "The Series", Evening.AddHours(1), Evening.AddHours(1.5), "Pilot",
            "It begins.", IptvCategory.Series, 1, 2, null);
        var itemLess = new IptvProgramme(MoviesId, 12, "Tom & Jerry <live>\u0001", Evening, Evening.AddHours(1), null, null,
            null, null, null, null);

        var programmes = await ProgrammesAsync([News, Movies], [movie, episode, itemLess]);

        Assert.Equal(
            [
                "<programme start=\"20261204183000 +0000\" stop=\"20261204193000 +0000\" channel=\"11111111000000000000000000000001\">"
                + "<title>Tom &amp; Jerry &lt;live&gt;</title></programme>",
                "<programme start=\"20261204193000 +0000\" stop=\"20261204200000 +0000\" channel=\"11111111000000000000000000000001\">"
                + "<title>The Series</title><sub-title>Pilot</sub-title><desc>It begins.</desc><category lang=\"en\">Series</category>"
                + "<episode-num system=\"xmltv_ns\">0.1.</episode-num><episode-num system=\"onscreen\">S01E02</episode-num></programme>",
                "<programme start=\"20261204183000 +0000\" stop=\"20261204203000 +0000\" channel=\"22222222000000000000000000000002\">"
                + "<title>The Movie</title><desc>A film.</desc><date>2010</date><category lang=\"en\">Movie</category></programme>",
            ],
            programmes);
    }

    [Fact]
    public async Task Times_are_written_in_utc_whatever_the_offset()
    {
        var start = new DateTimeOffset(2026, 12, 4, 20, 15, 0, TimeSpan.FromHours(1));
        var programme = new IptvProgramme(MoviesId, 1, "T", start, start.AddMinutes(45), null, null, null, null, null, null);

        var element = XElement.Parse((await ProgrammesAsync([Movies], [programme])).Single());

        Assert.Equal("20261204191500 +0000", element.Attribute("start")?.Value);
        Assert.Equal("20261204200000 +0000", element.Attribute("stop")?.Value);
    }

    [Theory]
    [InlineData(2, null, "<episode-num system=\"xmltv_ns\">1..</episode-num>")]
    [InlineData(null, 5, "<episode-num system=\"xmltv_ns\">.4.</episode-num>")]
    [InlineData(0, 5, "<episode-num system=\"xmltv_ns\">.4.</episode-num><episode-num system=\"onscreen\">S00E05</episode-num>")]
    [InlineData(12, 105, "<episode-num system=\"xmltv_ns\">11.104.</episode-num><episode-num system=\"onscreen\">S12E105</episode-num>")]
    [InlineData(null, null, "")]
    public async Task Episode_numbers_leave_unknown_parts_empty_and_onscreen_needs_both(int? season, int? episode, string expected)
    {
        var programme = new IptvProgramme(MoviesId, 1, "T", Evening, Evening.AddHours(1), null, null, null, season, episode, null);

        var element = XElement.Parse((await ProgrammesAsync([Movies], [programme])).Single());

        Assert.Equal(expected, string.Concat(element.Elements("episode-num").Select(e => e.ToString(SaveOptions.DisableFormatting))));
    }

    [Fact]
    public async Task A_programme_of_an_unlisted_channel_is_left_out()
    {
        var hidden = new IptvProgramme(Guid.Parse("99999999-0000-0000-0000-000000000009"), 1, "Hidden", Evening,
            Evening.AddHours(1), null, null, null, null, null, null);

        Assert.Empty(await ProgrammesAsync([Movies], [hidden]));
    }

    private static async Task<List<string>> ProgrammesAsync(IReadOnlyList<IptvChannel> channels, IReadOnlyList<IptvProgramme> programmes)
    {
        var document = XDocument.Parse(Encoding.UTF8.GetString(await WriteAsync(channels, programmes)));
        return [.. document.Root!.Elements("programme").Select(e => e.ToString(SaveOptions.DisableFormatting))];
    }

    private static async Task<byte[]> WriteAsync(IReadOnlyList<IptvChannel> channels, IReadOnlyList<IptvProgramme> programmes)
    {
        using var stream = new MemoryStream();
        await XmltvWriter.WriteAsync(stream, channels, programmes, Urls, TestContext.Current.CancellationToken);
        return stream.ToArray();
    }
}
