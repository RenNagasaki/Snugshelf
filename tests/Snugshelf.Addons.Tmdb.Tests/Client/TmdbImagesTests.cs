using System.Net;
using Snugshelf.Addons.Abstractions.Providers;

namespace Snugshelf.Addons.Tmdb.Tests;

public sealed class TmdbImagesTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static Func<HttpResponseMessage> Bytes(byte[] bytes) => () => new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(bytes) };

    /// <summary>A body whose length the answer does not name.</summary>
    private static Func<HttpResponseMessage> Unannounced(int length) =>
        () => new HttpResponseMessage(HttpStatusCode.OK) { Content = new UnannouncedContent(new byte[length]) };

    private sealed class UnannouncedContent(byte[] bytes) : HttpContent
    {
        protected override Task SerializeToStreamAsync(Stream stream, TransportContext? context) => stream.WriteAsync(bytes, 0, bytes.Length);

        protected override Task<Stream> CreateContentReadStreamAsync() => Task.FromResult<Stream>(new MemoryStream(bytes));

        protected override bool TryComputeLength(out long length)
        {
            length = 0;
            return false;
        }
    }

    [Theory]
    [InlineData("w185")]
    [InlineData("w300")]
    [InlineData("w780")]
    [InlineData("w1280")]
    [InlineData("h632")]
    public async Task An_image_comes_in_its_size_from_the_fixed_host_without_a_key(string size)
    {
        var tmdb = new TmdbFixture(key: "");
        tmdb.Handler.On($"/t/p/{size}/abc_D-1.jpg", Bytes([1, 2, 3]));

        Assert.Equal([1, 2, 3], await tmdb.Images.GetAsync("abc_D-1.jpg", size, Ct));

        Assert.Equal(["images"], tmdb.Http.Names);
        Assert.Equal($"https://image.tmdb.org/t/p/{size}/abc_D-1.jpg", Assert.Single(tmdb.Handler.Requests).RequestUri!.AbsoluteUri);
    }

    [Fact]
    public void Photos_have_their_own_size_and_the_default_is_the_smallest()
    {
        IProviderImages images = new TmdbFixture().Images;

        Assert.Equal(["w185", "w300", "w780", "w1280", "h632"], images.Sizes);
        Assert.Equal("h632", images.PhotoSize);
    }

    [Theory]
    [InlineData("abc.gif", "w185")]
    [InlineData("../abc.jpg", "w185")]
    [InlineData("a/b.jpg", "w185")]
    [InlineData("/abc.jpg", "w185")]
    [InlineData("a.b.jpg", "w185")]
    [InlineData("abc.jpg\n", "w185")]
    [InlineData("", "w185")]
    [InlineData("abc.jpg", "original")]
    [InlineData("abc.jpg", "W185")]
    public async Task An_unknown_key_or_size_is_null_and_asks_nothing(string key, string size)
    {
        var tmdb = new TmdbFixture();

        Assert.Null(await tmdb.Images.GetAsync(key, size, Ct));
        Assert.Empty(tmdb.Handler.Requests);
    }

    [Fact]
    public async Task A_redirect_is_an_outage_and_not_followed()
    {
        var tmdb = new TmdbFixture();
        tmdb.Handler.On("/t/p/w185/abc.jpg", () => new HttpResponseMessage(HttpStatusCode.Found)
        {
            Headers = { Location = new Uri("https://image.tmdb.org/t/p/w185/other.jpg") },
        }).On("/t/p/w185/other.jpg", Bytes([1]));

        var failure = await Assert.ThrowsAsync<ProviderUnavailableException>(() => tmdb.Images.GetAsync("abc.jpg", "w185", Ct));

        Assert.Equal("The TMDB image host answered 302.", failure.Message);
        Assert.Single(tmdb.Handler.Requests);
    }

    [Theory]
    [InlineData(HttpStatusCode.NotFound)]
    [InlineData(HttpStatusCode.InternalServerError)]
    public async Task An_error_status_is_an_outage(HttpStatusCode status)
    {
        var tmdb = new TmdbFixture();
        tmdb.Handler.On("/t/p/w185/abc.jpg", "", status);

        await Assert.ThrowsAsync<ProviderUnavailableException>(() => tmdb.Images.GetAsync("abc.jpg", "w185", Ct));
    }

    [Fact]
    public async Task Ten_mebibytes_are_the_most_with_and_without_a_named_length()
    {
        const int max = 10 * 1024 * 1024;
        var tmdb = new TmdbFixture();
        tmdb.Handler.On("/t/p/w185/most.jpg", Unannounced(max))
            .On("/t/p/w185/named.jpg", Bytes(new byte[max + 1]))
            .On("/t/p/w185/unnamed.jpg", Unannounced(max + 1));

        Assert.Equal(max, (await tmdb.Images.GetAsync("most.jpg", "w185", Ct))!.Length);
        await Assert.ThrowsAsync<ProviderUnavailableException>(() => tmdb.Images.GetAsync("named.jpg", "w185", Ct));
        await Assert.ThrowsAsync<ProviderUnavailableException>(() => tmdb.Images.GetAsync("unnamed.jpg", "w185", Ct));
    }

    [Fact]
    public async Task A_silent_image_host_is_an_outage_after_the_budget_of_a_request()
    {
        var silent = new SilentHandler();
        var tmdb = new TmdbFixture(handler: silent);

        var call = tmdb.Images.GetAsync("abc.jpg", "w185", Ct);
        await silent.NextRequestAsync(Ct);
        tmdb.Clock.Advance(TimeSpan.FromSeconds(4.5));

        await Assert.ThrowsAsync<ProviderUnavailableException>(() => call);
    }

    [Theory]
    [InlineData("/abc.jpg", "abc.jpg")]
    [InlineData("abc.jpg", null)]
    [InlineData("/a/b.jpg", null)]
    [InlineData(null, null)]
    public void The_key_is_the_path_without_its_slash(string? path, string? key) => Assert.Equal(key, TmdbImages.KeyOf(path));
}
