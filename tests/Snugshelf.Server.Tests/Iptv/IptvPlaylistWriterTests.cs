using Microsoft.AspNetCore.Http;
using Snugshelf.Server.Iptv;

namespace Snugshelf.Server.Tests.Iptv;

public sealed class IptvPlaylistWriterTests
{
    private const string Key = "snk1_AAAAAAAAAAAAAAAAAAAAb-_9zzzzzzzzzzzzzzzzzzz";
    private static readonly IptvUrls Urls = new("https", new HostString("tv.example.org"), "/media", Key);

    [Fact]
    public void Writes_the_exact_playlist_ordered_by_number_with_sanitized_names()
    {
        var news = new IptvChannel(Guid.Parse("22222222-0000-0000-0000-000000000002"), 2, "News \"24\", live\r\nnow", null);
        var movies = new IptvChannel(Guid.Parse("11111111-0000-0000-0000-000000000001"), 1, "Movies", "0a1b2c");

        var text = IptvPlaylistWriter.Write([news, movies], Urls);

        const string expected =
            "#EXTM3U url-tvg=\"https://tv.example.org/media/api/v1/iptv/guide.xml?api_key=" + Key + "\" x-tvg-url=\"https://tv.example.org/media/api/v1/iptv/guide.xml?api_key=" + Key + "\"\n"
            + "#EXTINF:-1 tvg-id=\"11111111000000000000000000000001\" tvg-chno=\"1\" tvg-name=\"Movies\" tvg-logo=\"https://tv.example.org/media/api/v1/iptv/channels/11111111-0000-0000-0000-000000000001/logo?api_key=" + Key + "&v=0a1b2c\" group-title=\"Snugshelf\",Movies\n"
            + "#KODIPROP:inputstream=inputstream.adaptive\n"
            + "#KODIPROP:mimetype=application/vnd.apple.mpegurl\n"
            + "https://tv.example.org/media/api/v1/iptv/channels/11111111-0000-0000-0000-000000000001/stream.m3u8?api_key=" + Key + "\n"
            + "#EXTINF:-1 tvg-id=\"22222222000000000000000000000002\" tvg-chno=\"2\" tvg-name=\"News '24', livenow\" group-title=\"Snugshelf\",News \"24\", livenow\n"
            + "#KODIPROP:inputstream=inputstream.adaptive\n"
            + "#KODIPROP:mimetype=application/vnd.apple.mpegurl\n"
            + "https://tv.example.org/media/api/v1/iptv/channels/22222222-0000-0000-0000-000000000002/stream.m3u8?api_key=" + Key + "\n";
        Assert.Equal(expected, text);
    }

    [Fact]
    public void Same_number_is_ordered_by_id()
    {
        var second = new IptvChannel(Guid.Parse("bbbbbbbb-0000-0000-0000-000000000000"), 5, "B", null);
        var first = new IptvChannel(Guid.Parse("aaaaaaaa-0000-0000-0000-000000000000"), 5, "A", null);

        var lines = IptvPlaylistWriter.Write([second, first], Urls).Split('\n');

        Assert.Equal("#EXTINF:-1 tvg-id=\"aaaaaaaa000000000000000000000000\" tvg-chno=\"5\" tvg-name=\"A\" group-title=\"Snugshelf\",A", lines[1]);
        Assert.Equal("#EXTINF:-1 tvg-id=\"bbbbbbbb000000000000000000000000\" tvg-chno=\"5\" tvg-name=\"B\" group-title=\"Snugshelf\",B", lines[5]);
    }

    [Fact]
    public void No_channels_give_only_the_header()
    {
        var text = IptvPlaylistWriter.Write([], new IptvUrls("http", new HostString("h"), null, "k"));

        Assert.Equal("#EXTM3U url-tvg=\"http://h/api/v1/iptv/guide.xml?api_key=k\" x-tvg-url=\"http://h/api/v1/iptv/guide.xml?api_key=k\"\n", text);
    }
}
