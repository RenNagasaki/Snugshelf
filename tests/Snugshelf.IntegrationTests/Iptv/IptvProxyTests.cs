using System.Net;
using System.Xml.Linq;
using Snugshelf.Core.Data;
using Snugshelf.IntegrationTests.Database;
using Snugshelf.IntegrationTests.Http;
using Snugshelf.IntegrationTests.LiveTv.Runs.Viewers;
using Snugshelf.IntegrationTests.LiveTv.Schedule;
using Snugshelf.IntegrationTests.Postgres;

namespace Snugshelf.IntegrationTests.Iptv;

/// <summary>
/// Absolute URLs behind a reverse proxy (work package m6-iptv, decision 7): scheme from <c>X-Forwarded-Proto</c> of a
/// trusted proxy only, the <c>Host</c> header as received, the prefix from <c>Http:BaseUrl</c> whether or not the proxy cut
/// it off, in M3U, XMLTV and the stream <c>Location</c>. Both providers, live runtime faked.
/// </summary>
public sealed class IptvProxyTests(PostgresFixture postgres)
{
    private const string Proxy = "198.51.100.1";
    private const string Untrusted = "192.0.2.77";
    private const string PublicHost = "tv.example.org";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static async Task<HttpResponseMessage> SendAsync(LiveViewerRig rig, string path, string key, string from)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, $"http://{PublicHost}{path}?api_key={Uri.EscapeDataString(key)}");
        request.Headers.Add("X-Forwarded-Proto", "https");
        request.Headers.Add("X-Forwarded-For", "203.0.113.50");
        ClientAddressFilter.SetOn(request, IPAddress.Parse(from));
        return await rig.Host.Client.SendAsync(request, Ct);
    }

    /// <summary>Every absolute URL of the three answers for one request path prefix and client address.</summary>
    private static async Task<List<string>> UrlsAsync(LiveViewerRig rig, string prefix, string key, string from)
    {
        var urls = new List<string>();
        using (var playlist = await SendAsync(rig, prefix + "/api/v1/iptv/channels.m3u", key, from))
        {
            Assert.Equal(HttpStatusCode.OK, playlist.StatusCode);
            var text = await playlist.Content.ReadAsStringAsync(Ct);
            urls.AddRange(text.Split('\n').Where(l => l.StartsWith("http", StringComparison.Ordinal)));
            urls.AddRange(text.Split('"').Where(v => v.StartsWith("http", StringComparison.Ordinal)));
        }
        using (var guide = await SendAsync(rig, prefix + "/api/v1/iptv/guide.xml", key, from))
        {
            Assert.Equal(HttpStatusCode.OK, guide.StatusCode);
            urls.AddRange(XDocument.Parse(await guide.Content.ReadAsStringAsync(Ct)).Descendants("icon").Select(i => i.Attribute("src")!.Value));
        }
        using (var stream = await SendAsync(rig, $"{prefix}/api/v1/iptv/channels/{rig.ChannelId}/stream.m3u8", key, from))
        {
            Assert.Equal(HttpStatusCode.Found, stream.StatusCode);
            urls.Add(stream.Headers.Location!.AbsoluteUri);
        }
        return urls;
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Urls_take_the_trusted_proxys_scheme_the_host_header_and_the_base_url_with_or_without_the_prefix_in_the_path(DatabaseKind kind)
    {
        await using var rig = await LiveViewerRig.StartAsync(kind, postgres, ("Http:BaseUrl", "/media/"), ("Http:TrustedProxies", Proxy));
        var key = await rig.KeyAsync(rig.Play.Second);
        using (var logo = new ByteArrayContent(LogoApiTests.Png(8, 8)))
        {
            logo.Headers.ContentType = new("image/png");
            using var request = new HttpRequestMessage(HttpMethod.Put, $"/media/api/v1/channels/{rig.ChannelId}/logo") { Content = logo };
            request.Headers.Authorization = new("Bearer", rig.Play.Admin.AccessToken);
            using var stored = await rig.Host.Client.SendAsync(request, Ct);
            Assert.Equal(HttpStatusCode.OK, stored.StatusCode);
        }

        var withPrefix = await UrlsAsync(rig, "/media", key.Key, Proxy);
        var cutOff = await UrlsAsync(rig, "", key.Key, Proxy);
        var untrusted = await UrlsAsync(rig, "/media", key.Key, Untrusted);

        // Playlist: guide twice in the header, stream and logo of the channel; guide: the logo; stream: the Location.
        Assert.Equal(6, withPrefix.Count);
        Assert.All(withPrefix, u => Assert.StartsWith($"https://{PublicHost}/media/api/v1/", u, StringComparison.Ordinal));
        Assert.Equal(withPrefix.Take(5), cutOff.Take(5));
        Assert.All(cutOff, u => Assert.StartsWith($"https://{PublicHost}/media/api/v1/", u, StringComparison.Ordinal));
        Assert.Matches($"^https://{PublicHost}/media/api/v1/live/{rig.ChannelId}/[^/]+/1080p/live\\.m3u8$", withPrefix[^1]);
        Assert.Equal(6, untrusted.Count);
        Assert.All(untrusted, u => Assert.StartsWith($"http://{PublicHost}/media/api/v1/", u, StringComparison.Ordinal));
        Assert.Contains($"https://{PublicHost}/media/api/v1/iptv/channels/{rig.ChannelId}/stream.m3u8?api_key={Uri.EscapeDataString(key.Key)}", withPrefix);
    }
}
