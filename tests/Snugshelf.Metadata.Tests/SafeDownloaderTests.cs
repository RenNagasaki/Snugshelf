using System.Net;
using System.Net.Sockets;
using Snugshelf.Metadata.Http;

namespace Snugshelf.Metadata.Tests;

/// <summary>SSRF-Schutz (ARCHITECTURE §5): Loopback, Link-Local, Metadaten-Adressen, Größenlimit, Timeout.</summary>
public sealed class SafeDownloaderTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Theory]
    [InlineData("127.0.0.1")]
    [InlineData("127.10.0.5")]
    [InlineData("::1")]
    [InlineData("::ffff:127.0.0.1")]
    [InlineData("169.254.1.1")]
    [InlineData("169.254.169.254")]
    [InlineData("169.254.170.2")]
    [InlineData("100.100.100.200")]
    [InlineData("fd00:ec2::254")]
    [InlineData("fe80::1")]
    [InlineData("0.0.0.0")]
    [InlineData("::")]
    [InlineData("224.0.0.1")]
    [InlineData("ff02::1")]
    public void Blocked_addresses(string address) => Assert.True(AddressPolicy.IsBlocked(IPAddress.Parse(address)));

    [Theory]
    [InlineData("8.8.8.8")]
    [InlineData("192.168.1.10")]
    [InlineData("10.0.0.1")]
    [InlineData("100.64.0.1")]
    [InlineData("2001:db8::1")]
    public void Allowed_addresses(string address) => Assert.False(AddressPolicy.IsBlocked(IPAddress.Parse(address)));

    [Theory]
    [InlineData("http://127.0.0.1/poster.jpg")]
    [InlineData("http://[::1]/poster.jpg")]
    [InlineData("http://169.254.169.254/latest/meta-data/")]
    [InlineData("file:///etc/passwd")]
    [InlineData("ftp://example.org/poster.jpg")]
    public async Task Literal_blocked_targets_are_refused_before_any_request(string url)
    {
        var handler = new StubHandler();
        using var downloader = new SafeDownloader(handler, DownloadLimits.Default);

        await Assert.ThrowsAsync<DownloadRejectedException>(() => downloader.DownloadAsync(new Uri(url), Ct));
        Assert.Empty(handler.Requests);
    }

    [Fact]
    public async Task Host_names_resolving_to_loopback_never_get_a_connection()
    {
        // Echter Handler mit ConnectCallback: „localhost“ löst auf Loopback auf, der Listener darf keine Verbindung sehen.
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        using var downloader = new SafeDownloader(SafeDownloader.CreateHandler(), DownloadLimits.Default);

        var error = await Assert.ThrowsAsync<DownloadRejectedException>(() => downloader.DownloadAsync(new Uri($"http://localhost:{port}/x.jpg"), Ct));

        Assert.Contains("not allowed", error.Reason, StringComparison.Ordinal);
        Assert.False(listener.Pending());
    }

    [Fact]
    public async Task Too_large_bodies_are_cut_off()
    {
        using var downloader = new SafeDownloader(new BodyHandler(new byte[2048], announceLength: false), new DownloadLimits(1024, TimeSpan.FromSeconds(5)));

        var error = await Assert.ThrowsAsync<DownloadRejectedException>(() => downloader.DownloadAsync(new Uri("https://images.example.org/a.jpg"), Ct));

        Assert.Equal("Too large.", error.Reason);
    }

    [Fact]
    public async Task Announced_length_over_the_limit_is_refused()
    {
        using var downloader = new SafeDownloader(new BodyHandler(new byte[2048], announceLength: true), new DownloadLimits(1024, TimeSpan.FromSeconds(5)));

        var error = await Assert.ThrowsAsync<DownloadRejectedException>(() => downloader.DownloadAsync(new Uri("https://images.example.org/a.jpg"), Ct));

        Assert.Equal("Too large.", error.Reason);
    }

    [Fact]
    public async Task Slow_servers_time_out()
    {
        using var downloader = new SafeDownloader(new SlowHandler(), new DownloadLimits(1024, TimeSpan.FromMilliseconds(100)));

        var error = await Assert.ThrowsAsync<DownloadRejectedException>(() => downloader.DownloadAsync(new Uri("https://images.example.org/a.jpg"), Ct));

        Assert.Equal("Timed out.", error.Reason);
    }

    [Fact]
    public async Task Small_bodies_come_back()
    {
        using var downloader = new SafeDownloader(new BodyHandler([1, 2, 3], announceLength: true), DownloadLimits.Default);

        Assert.Equal([1, 2, 3], await downloader.DownloadAsync(new Uri("https://images.example.org/a.jpg"), Ct));
    }

    [Fact]
    public async Task Error_status_is_refused()
    {
        using var downloader = new SafeDownloader(new StubHandler(), DownloadLimits.Default);

        var error = await Assert.ThrowsAsync<DownloadRejectedException>(() => downloader.DownloadAsync(new Uri("https://images.example.org/missing.jpg"), Ct));

        Assert.Equal("HTTP 404.", error.Reason);
    }

    private sealed class BodyHandler(byte[] body, bool announceLength) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            HttpContent content = announceLength ? new ByteArrayContent(body) : new StreamContent(new UnknownLengthStream(body));
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = content });
        }
    }

    private sealed class SlowHandler : HttpMessageHandler
    {
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            await Task.Delay(TimeSpan.FromSeconds(30), cancellationToken);
            return new HttpResponseMessage(HttpStatusCode.OK);
        }
    }

    /// <summary>Ein Stream ohne Länge, wie ein Body mit Chunked-Encoding.</summary>
    private sealed class UnknownLengthStream(byte[] data) : MemoryStream(data)
    {
        public override bool CanSeek => false;
    }
}
