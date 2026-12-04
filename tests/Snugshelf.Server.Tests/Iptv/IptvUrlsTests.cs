using Microsoft.AspNetCore.Http;
using Snugshelf.Server.Iptv;

namespace Snugshelf.Server.Tests.Iptv;

public sealed class IptvUrlsTests
{
    private const string Key = "snk1_AAAAAAAAAAAAAAAAAAAAb-_9zzzzzzzzzzzzzzzzzzz";
    private static readonly Guid ChannelId = Guid.Parse("11111111-2222-3333-4444-555555555555");

    [Theory]
    [InlineData("/media", "https://tv.example.org/media/api/v1/iptv")]
    [InlineData("/media/", "https://tv.example.org/media/api/v1/iptv")]
    [InlineData(null, "https://tv.example.org/api/v1/iptv")]
    [InlineData("", "https://tv.example.org/api/v1/iptv")]
    public void Every_url_is_absolute_with_the_base_url_and_the_key(string? baseUrl, string root)
    {
        var urls = new IptvUrls("https", new HostString("tv.example.org"), baseUrl, Key);

        Assert.Equal(root + "/channels.m3u?api_key=" + Key, urls.Playlist());
        Assert.Equal(root + "/guide.xml?api_key=" + Key, urls.Guide());
        Assert.Equal(root + "/channels/11111111-2222-3333-4444-555555555555/stream.m3u8?api_key=" + Key, urls.Stream(ChannelId));
        Assert.Equal(root + "/channels/11111111-2222-3333-4444-555555555555/logo?api_key=" + Key + "&v=0a1b2c",
            urls.Logo(ChannelId, "0a1b2c"));
    }

    [Theory]
    [InlineData("/media", "api/v1/live/c/l1.x/1080p/live.m3u8", "https://tv.example.org/media/api/v1/live/c/l1.x/1080p/live.m3u8")]
    [InlineData("/media", "/api/v1/live/c/l1.x/1080p/live.m3u8", "https://tv.example.org/media/api/v1/live/c/l1.x/1080p/live.m3u8")]
    [InlineData(null, "api/v1/live/c/l1.x/1080p/live.m3u8", "https://tv.example.org/api/v1/live/c/l1.x/1080p/live.m3u8")]
    public void FromBase_puts_a_base_relative_path_under_the_base_url_without_the_key(string? baseUrl, string path, string expected)
    {
        var urls = new IptvUrls("https", new HostString("tv.example.org"), baseUrl, Key);

        Assert.Equal(expected, urls.FromBase(path));
    }

    [Fact]
    public void A_host_with_a_port_is_kept()
    {
        var urls = new IptvUrls("http", new HostString("192.0.2.10:8420"), null, Key);

        Assert.Equal("http://192.0.2.10:8420/api/v1/iptv/guide.xml?api_key=" + Key, urls.Guide());
    }

    [Fact]
    public void Key_and_hash_are_escaped()
    {
        var urls = new IptvUrls("http", new HostString("h"), null, "a b+c&d");

        Assert.Equal("http://h/api/v1/iptv/channels/11111111-2222-3333-4444-555555555555/logo?api_key=a%20b%2Bc%26d&v=x%2Fy",
            urls.Logo(ChannelId, "x/y"));
    }

    [Fact]
    public void From_takes_scheme_and_host_of_the_request_and_never_its_path_base()
    {
        var context = new DefaultHttpContext();
        context.Request.Scheme = "https";
        context.Request.Host = new HostString("tv.example.org");
        context.Request.PathBase = "/proxied";

        var withBase = IptvUrls.From(context.Request, "/media", Key);
        var withoutBase = IptvUrls.From(context.Request, null, Key);

        Assert.Equal("https://tv.example.org/media/api/v1/iptv/channels.m3u?api_key=" + Key, withBase.Playlist());
        Assert.Equal("https://tv.example.org/api/v1/iptv/channels.m3u?api_key=" + Key, withoutBase.Playlist());
    }
}
