using System.Net;
using Snugshelf.Core.Configuration;
using Snugshelf.Server.Addons.Downloads;

namespace Snugshelf.Server.Tests.Addons.Downloads;

/// <summary>
/// The download rules of work package scope item 6 through the fake address check and a fake primary handler: https
/// only (also after redirects, at most 5), blocked addresses for every target, private addresses by target, the
/// package and index size limits.
/// </summary>
public sealed class AddonDownloaderTests
{
    private const long MiB = 1024 * 1024;

    private static readonly byte[] Package = [0x50, 0x4B, 3, 4, 1, 2, 3];

    private readonly FakeAddressCheck _addresses = new FakeAddressCheck()
        .Map("public.example.org", "93.184.216.34")
        .Map("index.example.org", "192.168.1.10")
        .Map("other.example.org", "10.0.0.5")
        .Map("loopback.example.org", "127.0.0.1")
        .Map("linklocal.example.org", "169.254.20.1")
        .Map("metadata.example.org", "169.254.169.254")
        .Map("mixed.example.org", "127.0.0.1", "93.184.216.34");

    private readonly FakeAddonWeb _web = new();

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private AddonDownloader Downloader(int maxPackageMiB = 1) =>
        new(new FakeHttpClientFactory(_web), _addresses, new SnugshelfSettings { Addons = { MaxPackageMiB = maxPackageMiB } });

    private async Task<byte[]> DownloadAsync(string url, AddonDownloadTarget target, int maxPackageMiB = 1)
    {
        await using var download = await Downloader(maxPackageMiB).OpenPackageAsync(url, target, Ct);
        using var copy = new MemoryStream();
        await download.Content.CopyToAsync(copy, Ct);
        return copy.ToArray();
    }

    private async Task<AddonDownloadException> RefusedAsync(string url, AddonDownloadTarget target, int maxPackageMiB = 1) =>
        await Assert.ThrowsAsync<AddonDownloadException>(() => DownloadAsync(url, target, maxPackageMiB));

    [Theory]
    [InlineData("http://public.example.org/a.snugaddon")]
    [InlineData("ftp://public.example.org/a.snugaddon")]
    [InlineData("not a url")]
    public async Task A_url_that_is_not_https_is_refused_before_any_request(string url)
    {
        var refused = await RefusedAsync(url, AddonDownloadTarget.AdminEntered);

        Assert.Equal((400, "addon.url_not_allowed"), (refused.Status, refused.Code));
        Assert.Empty(_web.Requests);
    }

    [Fact]
    public async Task A_redirect_to_http_is_refused_and_not_followed()
    {
        _web.Redirect("https://public.example.org/a.snugaddon", "http://public.example.org/b.snugaddon")
            .Serve("http://public.example.org/b.snugaddon", Package);

        var refused = await RefusedAsync("https://public.example.org/a.snugaddon", AddonDownloadTarget.AdminEntered);

        Assert.Equal((400, "addon.url_not_allowed"), (refused.Status, refused.Code));
        Assert.Equal(["https://public.example.org/a.snugaddon"], _web.Requests);
    }

    [Theory]
    [InlineData("loopback.example.org")]
    [InlineData("linklocal.example.org")]
    [InlineData("metadata.example.org")]
    [InlineData("127.0.0.1")]
    [InlineData("[::1]")]
    [InlineData("[fe80::1]")]
    public async Task Blocked_addresses_are_refused_even_for_an_admin_entered_url(string host)
    {
        _web.Serve($"https://{host}/a.snugaddon", Package);

        var refused = await RefusedAsync($"https://{host}/a.snugaddon", AddonDownloadTarget.AdminEntered);

        Assert.Equal((400, "addon.url_not_allowed", "problems.addon.url_not_allowed.address"), (refused.Status, refused.Code, refused.Text?.Key));
        Assert.Empty(_web.Requests);
    }

    [Fact]
    public async Task A_host_with_a_blocked_and_a_public_address_is_allowed()
    {
        _web.Serve("https://mixed.example.org/a.snugaddon", Package);

        Assert.Equal(Package, await DownloadAsync("https://mixed.example.org/a.snugaddon", AddonDownloadTarget.PublicOnly));
    }

    [Fact]
    public async Task A_private_address_is_allowed_for_an_admin_entered_url()
    {
        _web.Serve("https://other.example.org/a.snugaddon", Package);

        Assert.Equal(Package, await DownloadAsync("https://other.example.org/a.snugaddon", AddonDownloadTarget.AdminEntered));
    }

    [Fact]
    public async Task A_private_address_is_allowed_for_a_package_url_on_the_index_host()
    {
        _web.Serve("https://index.example.org/pkg/a.snugaddon", Package);
        var target = AddonDownloadTarget.ListedBy(new Uri("https://INDEX.example.org/index.json"));

        Assert.Equal(Package, await DownloadAsync("https://index.example.org/pkg/a.snugaddon", target));
    }

    [Fact]
    public async Task A_private_address_is_refused_for_a_package_url_on_another_host_than_the_index()
    {
        _web.Serve("https://other.example.org/a.snugaddon", Package);
        var target = AddonDownloadTarget.ListedBy(new Uri("https://index.example.org/index.json"));

        var refused = await RefusedAsync("https://other.example.org/a.snugaddon", target);

        Assert.Equal((400, "addon.url_not_allowed"), (refused.Status, refused.Code));
        Assert.Empty(_web.Requests);
    }

    [Fact]
    public async Task A_redirect_from_the_index_host_to_another_private_host_is_refused()
    {
        _web.Redirect("https://index.example.org/a.snugaddon", "https://other.example.org/a.snugaddon")
            .Serve("https://other.example.org/a.snugaddon", Package);
        var target = AddonDownloadTarget.ListedBy(new Uri("https://index.example.org/index.json"));

        var refused = await RefusedAsync("https://index.example.org/a.snugaddon", target);

        Assert.Equal("addon.url_not_allowed", refused.Code);
        Assert.Equal(["https://index.example.org/a.snugaddon"], _web.Requests);
    }

    [Fact]
    public async Task Public_only_refuses_a_private_address_and_allows_a_public_one()
    {
        _web.Serve("https://other.example.org/a.snugaddon", Package).Serve("https://public.example.org/a.snugaddon", Package);

        var refused = await RefusedAsync("https://other.example.org/a.snugaddon", AddonDownloadTarget.PublicOnly);

        Assert.Equal("addon.url_not_allowed", refused.Code);
        Assert.Equal(Package, await DownloadAsync("https://public.example.org/a.snugaddon", AddonDownloadTarget.PublicOnly));
    }

    [Fact]
    public async Task Five_redirects_are_followed_with_relative_locations()
    {
        for (var i = 0; i < 5; i++)
            _web.Redirect($"https://public.example.org/r{i}", $"/r{i + 1}", i % 2 == 0 ? HttpStatusCode.MovedPermanently : HttpStatusCode.TemporaryRedirect);
        _web.Serve("https://public.example.org/r5", Package);

        await using var download = await Downloader().OpenPackageAsync("https://public.example.org/r0", AddonDownloadTarget.PublicOnly, Ct);

        Assert.Equal("https://public.example.org/r5", download.Url.AbsoluteUri);
        Assert.Equal(6, _web.Requests.Count);
    }

    [Fact]
    public async Task A_sixth_redirect_fails_the_download()
    {
        for (var i = 0; i < 6; i++)
            _web.Redirect($"https://public.example.org/r{i}", $"https://public.example.org/r{i + 1}");
        _web.Serve("https://public.example.org/r6", Package);

        var refused = await RefusedAsync("https://public.example.org/r0", AddonDownloadTarget.PublicOnly);

        Assert.Equal((502, "addon.download_failed"), (refused.Status, refused.Code));
        Assert.Equal(6, _web.Requests.Count);
    }

    [Fact]
    public async Task An_error_status_fails_the_download()
    {
        _web.Status("https://public.example.org/a.snugaddon", HttpStatusCode.InternalServerError);

        var refused = await RefusedAsync("https://public.example.org/a.snugaddon", AddonDownloadTarget.PublicOnly);

        Assert.Equal((502, "addon.download_failed"), (refused.Status, refused.Code));
    }

    [Fact]
    public async Task An_unknown_host_fails_the_download()
    {
        var refused = await RefusedAsync("https://unknown.example.org/a.snugaddon", AddonDownloadTarget.PublicOnly);

        Assert.Equal((502, "addon.download_failed"), (refused.Status, refused.Code));
    }

    [Fact]
    public async Task An_announced_length_above_the_limit_is_refused_before_reading()
    {
        _web.Serve("https://public.example.org/a.snugaddon", new byte[MiB + 1]);

        var refused = await Assert.ThrowsAsync<AddonDownloadException>(() =>
            Downloader().OpenPackageAsync("https://public.example.org/a.snugaddon", AddonDownloadTarget.PublicOnly, Ct));

        Assert.Equal((413, "addon.package_too_large"), (refused.Status, refused.Code));
    }

    [Fact]
    public async Task A_body_without_length_is_refused_while_reading_past_the_limit()
    {
        _web.Serve("https://public.example.org/a.snugaddon", new byte[MiB + 1], announceLength: false);

        var refused = await RefusedAsync("https://public.example.org/a.snugaddon", AddonDownloadTarget.PublicOnly);

        Assert.Equal((413, "addon.package_too_large"), (refused.Status, refused.Code));
    }

    [Fact]
    public async Task A_body_of_exactly_the_limit_is_read_completely()
    {
        _web.Serve("https://public.example.org/a.snugaddon", new byte[MiB], announceLength: false);

        Assert.Equal(MiB, (await DownloadAsync("https://public.example.org/a.snugaddon", AddonDownloadTarget.PublicOnly)).LongLength);
    }

    [Fact]
    public async Task An_index_is_read_from_a_private_admin_entered_host()
    {
        _web.Serve("https://index.example.org/index.json", "{}"u8.ToArray());

        Assert.Equal("{}"u8.ToArray(), await Downloader().FetchIndexAsync("https://index.example.org/index.json", Ct));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task An_index_above_1_MiB_is_an_invalid_repository(bool announceLength)
    {
        _web.Serve("https://index.example.org/index.json", new byte[AddonDownloader.MaxIndexBytes + 1], announceLength);

        var refused = await Assert.ThrowsAsync<AddonDownloadException>(() => Downloader().FetchIndexAsync("https://index.example.org/index.json", Ct));

        Assert.Equal((400, "addon.repository_invalid"), (refused.Status, refused.Code));
    }

    [Theory]
    [InlineData("127.0.0.1")]
    [InlineData("10.0.0.5")]
    [InlineData("169.254.169.254")]
    public async Task The_connect_callback_refuses_an_address_the_request_target_does_not_allow(string address)
    {
        _addresses.Map("rebound.example.org", address);
        using var handler = AddonDownloader.CreatePrimaryHandler(_addresses);
        handler.UseProxy = false;
        using var client = new HttpClient(handler);
        using var request = new HttpRequestMessage(HttpMethod.Get, "https://rebound.example.org/a.snugaddon");
        request.Options.Set(AddonDownloader.TargetOption, AddonDownloadTarget.PublicOnly);

        var failure = await Assert.ThrowsAsync<HttpRequestException>(() => client.SendAsync(request, Ct));

        Assert.Equal("addon.url_not_allowed", Assert.IsType<AddonDownloadException>(failure.InnerException).Code);
    }
}
