using System.Net;
using System.Net.Http.Headers;
using Microsoft.Extensions.DependencyInjection;
using SkiaSharp;
using Snugshelf.Addons.Abstractions.Catalogue;
using Snugshelf.Addons.Abstractions.Metadata;
using Snugshelf.Addons.Abstractions.Providers;
using Snugshelf.Core.Data;
using Snugshelf.Core.Entities;
using Snugshelf.Core.Security;
using Snugshelf.IntegrationTests.Database;
using Snugshelf.IntegrationTests.Metadata;
using Snugshelf.IntegrationTests.Postgres;
using Snugshelf.Metadata.Discover;
using Snugshelf.Metadata.Images;
using Snugshelf.Metadata.People;
using Snugshelf.Metadata.Providers;

namespace Snugshelf.IntegrationTests.Images;

/// <summary>
/// <c>GET /images/tmdb/{name}</c> and <c>GET /people/{id}/photo</c> take their bytes from the images of the registered
/// provider: without a key too, person photos in its photo size, 502 for what is not cached while it is absent.
/// </summary>
public sealed class TmdbImageSourceTests(PostgresFixture postgres)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static readonly byte[] Bytes = FakeWeb.Png(20, 30, SKColors.Teal);

    /// <summary>The one registered provider <paramref name="id"/>; <see cref="Registered"/> off is a start without it.</summary>
    private sealed class OneProvider(string id, string? photoSize) : IMetadataProviders, ICatalogueProviders, IMetadataProvider, IProviderImages
    {
        public bool Registered { get; set; } = true;

        public List<(string Key, string Size)> Requests { get; } = [];

        public IReadOnlyList<string> Kinds { get; } = ["movie"];

        public IProviderImages? Images => this;

        public IReadOnlyList<string> Sizes { get; } = ["w185", "w300", "w780", "w1280", "h632"];

        public string? PhotoSize => photoSize;

        IMetadataProvider? IMetadataProviders.Find(string provider) => Registered && provider == id ? this : null;

        ICatalogueProvider? ICatalogueProviders.Find(string provider) => null;

        public Task<MetadataMatch?> MatchAsync(MetadataQuery query, CancellationToken cancellationToken) => Task.FromResult<MetadataMatch?>(null);

        public Task<MetadataResult?> GetAsync(MetadataQuery query, CancellationToken cancellationToken) => Task.FromResult<MetadataResult?>(null);

        public Task<byte[]?> GetAsync(string key, string size, CancellationToken cancellationToken)
        {
            Requests.Add((key, size));
            if (key == "down.jpg")
                throw new ProviderUnavailableException("down");
            return Task.FromResult(key == "unknown.jpg" ? null : Bytes);
        }
    }

    private Task<ItemHost> StartAsync(DatabaseKind kind, FakeWeb web, OneProvider provider) => ItemHost.StartAsync(kind, postgres, s =>
    {
        FakeProviders.Use(s, web);
        s.AddSingleton(new ProviderImageSources(provider, provider));
    });

    private static string Sign(ItemHost host, Guid user, string reference) =>
        Uri.EscapeDataString(host.Host.Services.GetRequiredService<IMediaUrlSigner>().SignProviderImage(user, 0, reference));

    private static string PosterUrl(ItemHost host, string name) => $"api/v1/images/tmdb/{name}?st={Sign(host, host.AdminId, "tmdb:/" + name)}";

    private static async Task<string> PhotoUrlAsync(ItemHost host, string? provider, string photo)
    {
        var person = new Person { Name = photo, NameKey = photo, ProviderId = provider, ProviderKey = provider is null ? null : photo, ProfilePath = photo };
        await using var db = await host.ContextAsync();
        db.People.Add(person);
        await db.SaveChangesAsync(Ct);
        return $"api/v1/people/{person.Id}/photo?st={Sign(host, host.AdminId, PersonPhotoService.Reference(person.Id))}";
    }

    private static async Task<HttpStatusCode> StatusAsync(ItemHost host, string url)
    {
        using var response = await host.Client.GetAsync("/" + url, Ct);
        return response.StatusCode;
    }

    private static async Task<(HttpStatusCode, string)> RefusedAsync(ItemHost host, string url)
    {
        using var response = await host.Client.GetAsync("/" + url, Ct);
        return (response.StatusCode, await ItemHost.CodeAsync(response));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Images_and_person_photos_work_without_a_tmdb_key(DatabaseKind kind)
    {
        var web = new FakeWeb().Bytes("/t/p/w300/back.jpg", Bytes).Bytes("/t/p/h632/ann.jpg", Bytes);
        await using var host = await ItemHost.StartAsync(kind, postgres, s => FakeProviders.Use(s, web, withTmdb: false));

        using var image = await host.Client.GetAsync($"/api/v1/images/tmdb/back.jpg?st={Sign(host, host.AdminId, "tmdb-discover:w300:/back.jpg")}&size=w300", Ct);
        Assert.Equal(HttpStatusCode.OK, image.StatusCode);
        Assert.Equal(Bytes, await image.Content.ReadAsByteArrayAsync(Ct));
        Assert.Equal(HttpStatusCode.OK, await StatusAsync(host, await PhotoUrlAsync(host, "tmdb", "/ann.jpg")));

        Assert.Equal(["/t/p/w300/back.jpg", "/t/p/h632/ann.jpg"], web.Requests);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Every_signed_form_answers_the_bytes_of_the_provider(DatabaseKind kind)
    {
        var web = new FakeWeb();
        var provider = new OneProvider("tmdb", "h632");
        await using var host = await StartAsync(kind, web, provider);
        var user = await host.AddUserAsync();
        var forms = new (Guid User, string Name, string Reference, string? Size, string Type)[]
        {
            (host.AdminId, "a.jpg", "tmdb:/a.jpg", null, "image/jpeg"),
            (user, "b.png", "tmdb-profile:/b.png", null, "image/png"),
            (user, "c.jpg", "tmdb-discover:/c.jpg", null, "image/jpeg"),
            (user, "d.jpg", "tmdb-discover:w185:/d.jpg", "w185", "image/jpeg"),
            (user, "d.jpg", "tmdb-discover:w1280:/d.jpg", "w1280", "image/jpeg"),
        };

        foreach (var (signedFor, name, reference, size, type) in forms)
        {
            using var response = await host.Client.GetAsync(
                $"/api/v1/images/tmdb/{name}?st={Sign(host, signedFor, reference)}" + (size is null ? "" : $"&size={size}"), Ct);
            Assert.Equal((HttpStatusCode.OK, type), (response.StatusCode, response.Content.Headers.ContentType?.MediaType));
            Assert.Equal(new CacheControlHeaderValue { Private = true, MaxAge = TimeSpan.FromMinutes(10) }, response.Headers.CacheControl);
            Assert.Equal(Bytes, await response.Content.ReadAsByteArrayAsync(Ct));
        }

        Assert.Equal([("a.jpg", "w185"), ("b.png", "w185"), ("c.jpg", "w185"), ("d.jpg", "w185"), ("d.jpg", "w1280")], provider.Requests);
        Assert.Empty(web.Requests);
        // The size of person photos is no size of this route, whatever the provider serves.
        Assert.Equal((HttpStatusCode.BadRequest, "image.path_invalid"),
            await RefusedAsync(host, $"api/v1/images/tmdb/d.jpg?st={Sign(host, user, "tmdb-discover:h632:/d.jpg")}&size=h632"));
        foreach (var name in new[] { "down.jpg", "unknown.jpg" })
            Assert.Equal((HttpStatusCode.BadGateway, "metadata.provider_unavailable"), await RefusedAsync(host, PosterUrl(host, name)));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Without_the_provider_cached_images_stay_and_others_answer_502(DatabaseKind kind)
    {
        var web = new FakeWeb();
        var provider = new OneProvider("tmdb", "h632");
        await using var host = await StartAsync(kind, web, provider);
        var photo = await PhotoUrlAsync(host, "tmdb", "/seen.jpg");
        Assert.Equal(HttpStatusCode.OK, await StatusAsync(host, PosterUrl(host, "seen.jpg")));
        Assert.Equal(HttpStatusCode.OK, await StatusAsync(host, photo));

        provider.Registered = false;

        Assert.Equal(HttpStatusCode.OK, await StatusAsync(host, PosterUrl(host, "seen.jpg")));
        Assert.Equal(HttpStatusCode.OK, await StatusAsync(host, photo));
        Assert.Equal((HttpStatusCode.BadGateway, "metadata.provider_unavailable"), await RefusedAsync(host, PosterUrl(host, "new.jpg")));
        Assert.Equal((HttpStatusCode.BadGateway, "metadata.provider_unavailable"), await RefusedAsync(host, await PhotoUrlAsync(host, "tmdb", "/new.jpg")));
        Assert.Equal([("seen.jpg", "w185"), ("seen.jpg", "h632")], provider.Requests);
        Assert.Empty(web.Requests);
    }

    /// <summary>A person without a provider holds a TMDB path.</summary>
    [Theory]
    [InlineData("tmdb", null, "/p.jpg", "h632", "h632")]
    [InlineData("artdb", "artdb", "p.jpg", "h632", "h632")]
    [InlineData("artdb", "artdb", "p.jpg", null, "w185")]
    public async Task Person_photos_come_in_the_photo_size_else_in_the_first_size(
        string registered, string? stored, string photo, string? photoSize, string expected)
    {
        var provider = new OneProvider(registered, photoSize);
        await using var host = await StartAsync(DatabaseKind.Sqlite, new FakeWeb(), provider);

        Assert.Equal(HttpStatusCode.OK, await StatusAsync(host, await PhotoUrlAsync(host, stored, photo)));

        Assert.Equal([("p.jpg", expected)], provider.Requests);
    }
}
