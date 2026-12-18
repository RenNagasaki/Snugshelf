using System.Globalization;
using System.Net;
using System.Text.Json;
using System.Text.Json.Nodes;
using Snugshelf.Core.Data;
using Snugshelf.IntegrationTests.Database;
using Snugshelf.IntegrationTests.Postgres;
using Snugshelf.IntegrationTests.Views;
using Snugshelf.IntegrationTests.Views.Catalogue;
using Snugshelf.Server.Tests;

namespace Snugshelf.IntegrationTests.Etags;

/// <summary>
/// D157 (6): every JSON <c>GET</c> with signed image URLs answers through <c>ImageEtag</c>. Table-driven over the table in
/// <c>src/Snugshelf.Server/Api/etags.CLAUDE.md</c>: 200 with <c>ETag</c>, <c>Cache-Control: private, no-cache</c> and a signed URL
/// in the body; the same request with <c>If-None-Match</c> gives 304; after the image window moves, 200 with another
/// <c>ETag</c>. A second test keeps the table complete against the OpenAPI document. Both providers.
/// </summary>
public sealed class ImageEtagCoverageTests(PostgresFixture postgres)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    /// <summary><paramref name="View"/>: sent with a registered full catalogue; <paramref name="Images"/> false: no image in the answer today, only 200, ETag and 304 are checked.</summary>
    private sealed record Row(string Path, Func<EtagScene, string> Url, bool View = false, bool Images = true);

    private static readonly Row[] Rows =
    [
        new("/api/v1/items", s => "/items?limit=50"),
        new("/api/v1/items/{id}", s => $"/items/{s.MovieId}"),
        new("/api/v1/items/{id}/children", s => $"/items/{s.ShowId}/children"),
        new("/api/v1/items/{id}/extras", s => $"/items/{s.MovieId}/extras"),
        new("/api/v1/items/{id}/similar", s => $"/items/{s.MovieId}/similar"),
        new("/api/v1/items/{id}/match/candidates", s => $"/items/{s.MovieId}/match/candidates?query=matrix"),
        new("/api/v1/items/{id}/previews", s => $"/items/{s.MovieId}/previews"),
        new("/api/v1/libraries/{id}/unmatched", s => $"/libraries/{s.ShowLibraryId}/unmatched"),
        new("/api/v1/home", s => "/home?seed=7"),
        new("/api/v1/search", s => "/search?q=matrix"),
        new("/api/v1/people/{id}", s => $"/people/{s.PersonId}"),
        new("/api/v1/people/{id}/titles", s => $"/people/{s.PersonId}/titles"),
        new("/api/v1/users/me/history", s => "/users/me/history"),
        new("/api/v1/users/me/blocks", s => "/users/me/blocks"),
        new("/api/v1/surprise", s => "/surprise?seed=7"),
        new("/api/v1/libraries/{id}/collections", s => $"/libraries/{s.MovieLibraryId}/collections"),
        new("/api/v1/libraries/{id}/people", s => $"/libraries/{s.MovieLibraryId}/people?query=kea"),
        new("/api/v1/collections/{id}", s => $"/collections/{s.CollectionId}"),
        new("/api/v1/playlists/{id}", s => $"/playlists/{s.PlaylistId}"),
        new("/api/v1/admin/content", s => "/admin/content"),
        new("/api/v1/users/me", s => "/users/me"),
        new("/api/v1/users", s => "/users"),
        new("/api/v1/users/{id}", s => $"/users/{s.Host.AdminId}"),
        new("/api/v1/discover", s => "/discover?category=movies&list=trending"),
        new("/api/v1/discover/{kind}/{catalogueId}", s => "/discover/movie/tmdb:603"),
        new("/api/v1/discover/{kind}/{catalogueId}/details", s => "/discover/movie/tmdb:603/details"),
        new("/api/v1/discover/watchlist", s => "/discover/watchlist"),
        new("/api/v1/requests", s => "/requests"),
        new("/api/v1/requests/{id}", s => $"/requests/{s.RequestId}"),
        new("/api/v1/items/{id}/reviews", s => $"/items/{s.MovieId}/reviews"),
        new("/api/v1/recommendations/recipients", s => $"/recommendations/recipients?itemId={s.MovieId}"),
        new("/api/v1/recommendations", s => "/recommendations"),
        new("/api/v1/channels", s => "/channels"),
        new("/api/v1/channels/{id}", s => $"/channels/{s.ChannelId}"),
        new("/api/v1/guide", s => "/guide?from=" + Instant(EtagScene.Start) + "&to=" + Instant(EtagScene.Start.AddHours(6))),
        new("/api/v1/views/root", s => "/views/root", View: true, Images: false),
        new("/api/v1/views", s => "/views?route=" + Uri.EscapeDataString($"item/{s.MovieId}"), View: true),
        new("/api/v1/views/sections/{sectionId}", s => "/views/sections/header?route=" + Uri.EscapeDataString($"item/{s.MovieId}"), View: true),
    ];

    /// <summary>Schema properties that carry a signed image URL (D17): item images, TMDB pass-through images, avatars, channel logos, preview frames.</summary>
    private static readonly (string Schema, string Property)[] SignedImageProperties =
    [
        ("ItemImageView", "url"), ("UserBrief", "avatarUrl"), ("UserView", "avatarUrl"), ("OwnAvatarView", "avatarUrl"),
        ("ChannelSummary", "logoUrl"), ("ChannelView", "logoUrl"), ("GuideChannel", "logoUrl"), ("LogoResult", "logoUrl"),
        ("PersonView", "photoUrl"), ("PersonHit", "photoUrl"), ("ItemCreditView", "photoUrl"), ("DiscoverCreditView", "photoUrl"),
        ("DiscoverEntry", "posterUrl"), ("DiscoverTitleView", "posterUrl"), ("DiscoverDetailsView", "posterUrl"), ("DiscoverDetailsView", "backdropUrl"),
        ("DiscoverImageView", "url"), ("DiscoverImageView", "thumbUrl"), ("MatchCandidate", "posterUrl"), ("RequestView", "posterUrl"),
        ("PreviewsView", "urls"), ("SignedImage", "url"), ("ViewImage", "url"), ("SectionData", "items"), ("SectionData", "item"),
    ];

    private static string Instant(DateTimeOffset value) =>
        Uri.EscapeDataString(value.UtcDateTime.ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture));

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Every_image_list_revalidates_with_304_and_changes_its_etag_with_the_image_window(DatabaseKind kind)
    {
        await using var scene = await EtagScene.StartAsync(kind, postgres);
        var catalogue = await RegisterFullCatalogueAsync(scene);
        var failures = new List<string>();
        var first = new Dictionary<string, (string Etag, string? Catalogue)>(StringComparer.Ordinal);
        foreach (var row in Rows)
        {
            var url = row.Url(scene);
            var header = row.View ? catalogue : null;
            using var response = await scene.GetAsync(url, catalogue: header);
            var body = await response.Content.ReadAsStringAsync(Ct);
            if (response.StatusCode != HttpStatusCode.OK)
            {
                failures.Add($"{url}: {(int)response.StatusCode} {body}");
                continue;
            }
            if (response.Headers.ETag?.Tag is not { } etag)
            {
                failures.Add($"{url}: no ETag");
                continue;
            }
            if (response.Headers.CacheControl is not { Private: true, NoCache: true, NoStore: false, MaxAge: null, Public: false })
                failures.Add($"{url}: Cache-Control {response.Headers.CacheControl}");
            if (row.Images && !body.Contains("?st=", StringComparison.Ordinal) && !body.Contains("&st=", StringComparison.Ordinal))
                failures.Add($"{url}: no signed image URL in {body}");
            using var again = await scene.GetAsync(url, etag, header);
            if (again.StatusCode != HttpStatusCode.NotModified || again.Headers.ETag?.Tag != etag)
                failures.Add($"{url}: revalidation gave {(int)again.StatusCode} with ETag {again.Headers.ETag?.Tag}, expected 304 with {etag}");
            if (row.Images)
                first[url] = (etag, header);
        }

        scene.CrossImageWindow();
        foreach (var (url, (etag, header)) in first)
        {
            using var response = await scene.GetAsync(url, etag, header);
            if (response.StatusCode != HttpStatusCode.OK || response.Headers.ETag?.Tag is not { } next || next == etag)
                failures.Add($"{url}: after the window change {(int)response.StatusCode} with ETag {response.Headers.ETag?.Tag}, expected 200 with a new ETag");
        }
        Assert.True(failures.Count == 0, string.Join(Environment.NewLine, failures));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task The_table_lists_every_json_get_whose_answer_carries_a_signed_image_url(DatabaseKind kind)
    {
        await using var scene = await EtagScene.StartAsync(kind, postgres);
        using var response = await scene.Host.Client.GetAsync("/api/v1/openapi.json", Ct);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync(Ct));
        var schemas = document.RootElement.GetProperty("components").GetProperty("schemas");
        var memo = new Dictionary<string, bool>(StringComparer.Ordinal);

        var expected = new SortedSet<string>(StringComparer.Ordinal);
        foreach (var path in document.RootElement.GetProperty("paths").EnumerateObject())
        {
            if (!path.Value.TryGetProperty("get", out var get) || !get.GetProperty("responses").TryGetProperty("200", out var ok)
                || !ok.TryGetProperty("content", out var content) || !content.TryGetProperty("application/json", out var json))
                continue;
            if (References(json).Any(name => CarriesSignedUrl(name, schemas, memo, [])))
                expected.Add(path.Name);
        }

        var rows = new SortedSet<string>(Rows.Select(r => r.Path), StringComparer.Ordinal);
        Assert.True(expected.SetEquals(rows),
            $"missing rows: {string.Join(", ", expected.Except(rows))}; rows without signed URL: {string.Join(", ", rows.Except(expected))}");
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task A_random_pick_revalidates_only_for_the_same_seed_and_204_stays_without_etag(DatabaseKind kind)
    {
        await using var scene = await EtagScene.StartAsync(kind, postgres);
        var bySeed = new Dictionary<int, string>();
        for (var seed = 1; seed <= 32; seed++)
        {
            using var response = await scene.GetAsync($"/surprise?seed={seed}");
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            bySeed[seed] = response.Headers.ETag!.Tag;
        }
        var (seedA, etagA) = bySeed.First();
        var (seedB, etagB) = bySeed.First(p => p.Value != etagA);

        using var same = await scene.GetAsync($"/surprise?seed={seedA}", etagA);
        Assert.Equal(HttpStatusCode.NotModified, same.StatusCode);
        using var other = await scene.GetAsync($"/surprise?seed={seedB}", etagA);
        Assert.Equal(HttpStatusCode.OK, other.StatusCode);
        Assert.Equal(etagB, other.Headers.ETag?.Tag);
        using var none = await scene.GetAsync($"/surprise?libraryId={Guid.CreateVersion7()}&seed={seedA}", etagA);
        Assert.Equal(HttpStatusCode.NoContent, none.StatusCode);
        Assert.Null(none.Headers.ETag);
    }

    private static async Task<string> RegisterFullCatalogueAsync(EtagScene scene)
    {
        using var request = CatalogueSamples.Register(CatalogueSamples.Bytes(ViewTestKit.Body(KitCatalogue.Full)), TestAuth.Admin(scene.Host.AdminId));
        using var response = await scene.Host.Client.SendAsync(request, Ct);
        var text = await response.Content.ReadAsStringAsync(Ct);
        Assert.True(response.IsSuccessStatusCode, text);
        return JsonNode.Parse(text)!["hash"]!.GetValue<string>();
    }

    private static bool CarriesSignedUrl(string schema, JsonElement schemas, Dictionary<string, bool> memo, HashSet<string> visiting)
    {
        if (memo.TryGetValue(schema, out var known))
            return known;
        if (!visiting.Add(schema) || !schemas.TryGetProperty(schema, out var definition))
            return false;
        var result = (definition.TryGetProperty("properties", out var properties)
                && properties.EnumerateObject().Any(p => SignedImageProperties.Contains((schema, p.Name))))
            || References(definition).Any(name => CarriesSignedUrl(name, schemas, memo, visiting));
        visiting.Remove(schema);
        // A negative answer reached inside a cycle may be incomplete, so only the outermost one is kept.
        if (result || visiting.Count == 0)
            memo[schema] = result;
        return result;
    }

    private static IEnumerable<string> References(JsonElement element)
    {
        switch (element.ValueKind)
        {
            case JsonValueKind.Object:
                foreach (var property in element.EnumerateObject())
                {
                    if (property.Name == "$ref" && property.Value.GetString() is { } reference)
                        yield return reference[(reference.LastIndexOf('/') + 1)..];
                    else
                        foreach (var name in References(property.Value))
                            yield return name;
                }
                break;
            case JsonValueKind.Array:
                foreach (var item in element.EnumerateArray())
                    foreach (var name in References(item))
                        yield return name;
                break;
        }
    }
}
