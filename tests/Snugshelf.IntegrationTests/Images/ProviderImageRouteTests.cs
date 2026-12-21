using System.Net;
using Microsoft.Extensions.DependencyInjection;
using Snugshelf.Core.Data;
using Snugshelf.IntegrationTests.Addons;
using Snugshelf.IntegrationTests.Database;
using Snugshelf.IntegrationTests.Metadata;
using Snugshelf.IntegrationTests.Postgres;
using Snugshelf.Metadata.Images;

namespace Snugshelf.IntegrationTests.Images;

/// <summary>
/// <c>GET /images/provider/{providerId}/{key}</c> (<c>getProviderImage</c>, D169 (9)): the bytes of a signed provider image
/// with <c>ETag</c>, <c>Cache-Control: private, max-age=600</c> and <c>nosniff</c>, 304 on a matching
/// <c>If-None-Match</c>, 401 for a token of another key, 404 for an unknown key or provider, 400 for a size the provider
/// does not serve, 502 when the provider fails or answers no raster image. Both providers.
/// </summary>
public sealed class ProviderImageRouteTests(PostgresFixture postgres)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private async Task<(ItemHost Host, IProviderImageUrls Urls)> StartAsync(DatabaseKind kind)
    {
        var db = await TestDatabase.CreateAsync(kind, postgres, Ct);
        await AddonFixtures.InstallAsync(db, AddonFixture.Library);
        var host = await AddonFixtures.StartAsync(db, s =>
        {
            FakeProviders.Use(s, new FakeWeb(), withTmdb: false);
            ArtProvider.AddTo(s);
        });
        return (host, host.Host.Services.GetRequiredService<IProviderImageUrls>());
    }

    private static async Task<HttpResponseMessage> GetAsync(ItemHost host, string relativeUrl, string? etag = null)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, "/" + relativeUrl);
        if (etag is not null)
            request.Headers.TryAddWithoutValidation("If-None-Match", etag);
        return await host.Client.SendAsync(request, Ct);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task A_signed_provider_image_answers_its_bytes_with_cache_headers_and_304(DatabaseKind kind)
    {
        var (host, urls) = await StartAsync(kind);
        await using var _ = host;
        var url = urls.UrlFor(host.AdminId, 0, "bookdb", "harbour.png")!;

        using var response = await GetAsync(host, url);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(ArtProvider.Png, await response.Content.ReadAsByteArrayAsync(Ct));
        Assert.Equal("image/png", response.Content.Headers.ContentType!.MediaType);
        Assert.Equal((true, TimeSpan.FromSeconds(600)), (response.Headers.CacheControl!.Private, response.Headers.CacheControl.MaxAge));
        Assert.Equal(["nosniff"], response.Headers.GetValues("X-Content-Type-Options"));
        var etag = response.Headers.ETag!.Tag;
        Assert.Equal(ProviderImageService.ETagOf("bookdb", "harbour.png", "normal", ArtProvider.Png), etag);
        Assert.Matches("^\"[0-9a-f]{32}\"$", etag);

        using var again = await GetAsync(host, url, etag);
        Assert.Equal(HttpStatusCode.NotModified, again.StatusCode);
        Assert.Empty(await again.Content.ReadAsByteArrayAsync(Ct));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Wrong_tokens_unknown_images_and_failing_providers_are_refused(DatabaseKind kind)
    {
        var (host, urls) = await StartAsync(kind);
        await using var _ = host;
        var harbour = urls.UrlFor(host.AdminId, 0, "bookdb", "harbour.png")!;
        var query = harbour[harbour.IndexOf('?', StringComparison.Ordinal)..];

        async Task<(HttpStatusCode, string)> RefusedAsync(string url)
        {
            using var response = await GetAsync(host, url);
            return (response.StatusCode, await ItemHost.CodeAsync(response));
        }

        Assert.Equal((HttpStatusCode.Unauthorized, ImageService.TokenInvalidCode), await RefusedAsync("api/v1/images/provider/bookdb/long-road.png" + query));
        Assert.Equal((HttpStatusCode.Unauthorized, ImageService.TokenInvalidCode), await RefusedAsync("api/v1/images/provider/bookdb/harbour.png?size=normal"));
        Assert.Equal((HttpStatusCode.NotFound, ImageService.NotFoundCode), await RefusedAsync(urls.UrlFor(host.AdminId, 0, "bookdb", "missing.png")!));
        Assert.Equal((HttpStatusCode.NotFound, ImageService.NotFoundCode), await RefusedAsync("api/v1/images/provider/nobody/harbour.png" + query));
        Assert.Equal((HttpStatusCode.BadRequest, CandidatePosters.PathInvalidCode), await RefusedAsync("api/v1/images/provider/bookdb/harbour.png?size=w185"));
        Assert.Equal((HttpStatusCode.BadGateway, "metadata.provider_unavailable"), await RefusedAsync(urls.UrlFor(host.AdminId, 0, ArtProvider.ProviderId, ArtProvider.DownKey)!));
        Assert.Equal((HttpStatusCode.BadGateway, "metadata.provider_unavailable"), await RefusedAsync(urls.UrlFor(host.AdminId, 0, "bookdb", ArtProvider.SvgKey)!));
    }
}
