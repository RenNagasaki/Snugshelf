using Snugshelf.Core.Catalogue;
using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Snugshelf.Core.Data;
using Snugshelf.Core.Entities;
using Snugshelf.Core.Integrations;
using Snugshelf.Core.Requests;
using Snugshelf.Integrations.Arr;
using Snugshelf.IntegrationTests.Database;
using Snugshelf.IntegrationTests.Postgres;
using Snugshelf.IntegrationTests.Requests;
using Snugshelf.Server.Http;
using Snugshelf.Server.Tests;
using Snugshelf.Server.Views.Catalogue;
using static Snugshelf.IntegrationTests.Views.Enrichment.EnrichmentRequests;
using Snugshelf.IntegrationTests.Arr;

namespace Snugshelf.IntegrationTests.Views.Enrichment;

/// <summary>
/// Raw request operations with a catalogue (VIEWS.md 6.4, REQUESTS.md "Native apps"): store policy <c>apple</c>, the
/// admin field rule, unchanged answers without the header, the enriched ETag, the 409 scope and the quality state of
/// Discover, person titles, wishes and recommendations. Both providers.
/// </summary>
public sealed partial class RawRequestEnrichmentTests(PostgresFixture postgres)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private sealed record Scene(RequestRig Rig, Guid User, Guid RequestId, Guid PersonId, Guid TargetId)
    {
        public HttpClient Client => Rig.Running.Client;
    }

    /// <summary>
    /// jane's 4K request of The Matrix (603) sent to a 4K target with overrides and downloading at 40 %; the TMDB person 500
    /// played in it, and The Matrix is on popular movies.
    /// </summary>
    private static async Task<Scene> StartAsync(DatabaseKind kind, PostgresFixture postgres)
    {
        var rig = await RequestRig.StartAsync(kind, postgres);
        var instance = await rig.InstanceAsync(ArrKind.Radarr, "radarr4k.test");
        var target = await rig.TargetAsync(instance, new
        {
            name = "UHD", is4K = true, isDefault = true, qualityProfileId = 6, rootFolderPath = "/movies", tags = new[] { 3 },
            minimumAvailability = ArrMinimumAvailability.InCinemas, searchOnAdd = true,
        });
        var movies = await rig.LibraryAsync(RequestRig.Movies);
        var user = await rig.UserAsync("jane", u => (u.CanRequest4K, u.AutoApprove4K, u.CanRequestAdvanced) = (true, true, true), movies);
        rig.Tmdb.Json("/3/movie/popular", """{"page": 1, "total_pages": 1, "results": [{"id": 603, "title": "The Matrix"}]}""");
        rig.Tmdb.Json("/3/person/500/combined_credits", """{"id": 500, "cast": [{"id": 603, "media_type": "movie", "title": "The Matrix", "release_date": "1999-03-31"}], "crew": []}""");
        var request = await RequestRig.ReadAsync<RequestView>(await rig.CreateAsync(user, new { kind = "movie", catalogueId = "tmdb:603", is4K = true, qualityProfileId = 9, rootFolderPath = "/movies", tags = new[] { 3 } }));
        Assert.Equal(MediaRequestStatus.Sent, request.Status);
        var row = await rig.RowAsync(request.Id);
        rig.Scenario("radarr4k.test").Queue.Add(new JsonObject { ["id"] = 1, ["movieId"] = ArrRows.EntryOf(row), ["size"] = 1000, ["sizeleft"] = 600 });
        await rig.Sync.RunAsync(Ct);
        var person = new Person { Name = "Keanu", NameKey = "keanu", ProviderId = TransitionalCatalogue.TmdbProviderId, ProviderKey = "500", CatalogueSeenAt = RequestRig.Start };
        await using (var db = await rig.ContextAsync())
        {
            db.People.Add(person);
            await db.SaveChangesAsync(Ct);
        }
        return new Scene(rig, user, request.Id, person.Id, target);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Apple_list_and_get_requests_hide_how_the_title_arrives_and_without_the_header_stay_as_today(DatabaseKind kind)
    {
        var scene = await StartAsync(kind, postgres);
        await using var rig = scene.Rig;
        var auth = TestAuth.User(scene.User);
        var apple = await RegisterAsync(scene.Client, auth, ClientCatalogueValues.StorePolicyApple);

        using var plainResponse = await SendAsync(scene.Client, HttpMethod.Get, "/requests", auth);
        var plainBytes = await plainResponse.Content.ReadAsByteArrayAsync(Ct);
        var plain = JsonNode.Parse(plainBytes)!;
        var list = await JsonAsync(await SendAsync(scene.Client, HttpMethod.Get, "/requests", auth, apple, "de"));
        var single = await JsonAsync(await SendAsync(scene.Client, HttpMethod.Get, $"/requests/{scene.RequestId}", auth, apple, "de"));

        var raw = plain["items"]![0]!.AsObject();
        Assert.Equal(("sent", 0.4, "UHD", 9, "/movies", "[3]", false),
            (raw["status"]!.GetValue<string>(), raw["progress"]!.GetValue<double>(), raw["targetName"]!.GetValue<string>(),
             raw["qualityProfileId"]!.GetValue<int>(), raw["rootFolderPath"]!.GetValue<string>(), raw["tags"]!.ToJsonString(), raw["targetFallback"]!.GetValue<bool>()));
        var expected = raw.DeepClone().AsObject();
        foreach (var field in new[] { "targetId", "targetName", "qualityProfileId", "rootFolderPath", "tags", "failureCode", "progress" })
            expected[field] = null;
        expected["targetFallback"] = false;
        expected["labels"] = new JsonObject { ["status"] = "Angefragt", ["quality"] = "4K" };
        expected["view"] = new JsonObject { ["route"] = "discover/movie/tmdb:603", ["poster"] = raw["posterUrl"]!.GetValue<string>() };
        Assert.True(JsonNode.DeepEquals(expected, list["items"]![0]), list["items"]![0]!.ToJsonString());
        Assert.True(JsonNode.DeepEquals(expected, single), single.ToJsonString());
        Assert.Equal((plain["page"]!.ToJsonString(), plain["total"]!.ToJsonString()), (list["page"]!.ToJsonString(), list["total"]!.ToJsonString()));

        // Without the header: exactly the bytes and the ETag of the typed answer, as before the enrichment.
        var host = scene.Rig.Running.Host.Services;
        var page = (await host.GetRequiredService<IRequestService>().ListAsync(new RequestActor(scene.User, false), RequestScope.Mine, null, 1, Ct)).Value;
        var today = JsonSerializer.SerializeToUtf8Bytes(page, host.GetRequiredService<IOptions<Microsoft.AspNetCore.Http.Json.JsonOptions>>().Value.SerializerOptions);
        Assert.Equal(today, plainBytes);
        Assert.Equal(ImageEtag.Compute(today), plainResponse.Headers.ETag!.Tag);
        Assert.False(Enriched(plain));
        Assert.Empty(plainResponse.Headers.Vary);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Request_target_fields_only_for_an_admin_in_a_client_with_the_admin_capability(DatabaseKind kind)
    {
        var scene = await StartAsync(kind, postgres);
        await using var rig = scene.Rig;
        var user = TestAuth.User(scene.User);
        var admin = TestAuth.Admin(scene.Rig.AdminId);
        var userClient = await RegisterAsync(scene.Client, user, storePolicy: null, admin: true);
        var plainClient = await RegisterAsync(scene.Client, admin, storePolicy: null, admin: false, platform: "ios");
        var adminClient = await RegisterAsync(scene.Client, admin, storePolicy: null, admin: true, platform: "web");

        var asUser = (await JsonAsync(await SendAsync(scene.Client, HttpMethod.Get, "/requests", user, userClient, "de")))["items"]![0]!;
        var asAdminPlain = await JsonAsync(await SendAsync(scene.Client, HttpMethod.Get, $"/requests/{scene.RequestId}", admin, plainClient));
        var asAdmin = await JsonAsync(await SendAsync(scene.Client, HttpMethod.Get, $"/requests/{scene.RequestId}", admin, adminClient));

        static (string?, string?, int?, string?, string?, bool) Target(JsonNode r) =>
            (r["targetId"]?.GetValue<string>(), r["targetName"]?.GetValue<string>(), r["qualityProfileId"]?.GetValue<int>(),
             r["rootFolderPath"]?.GetValue<string>(), r["tags"]?.ToJsonString(), r["targetFallback"]!.GetValue<bool>());
        Assert.Equal((null, null, null, null, null, false), Target(asUser));
        Assert.Equal((null, null, null, null, null, false), Target(asAdminPlain));
        Assert.Equal((scene.TargetId.ToString(), "UHD", 9, "/movies", "[3]", false), Target(asAdmin));
        // The null policy keeps the arrival fields and the plain status text.
        Assert.Equal((0.4, "Gesendet"), (asUser["progress"]!.GetValue<double>(), asUser["labels"]!["status"]!.GetValue<string>()));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Enriched_etag_moves_with_language_and_catalogue_and_revalidates_unchanged(DatabaseKind kind)
    {
        var scene = await StartAsync(kind, postgres);
        await using var rig = scene.Rig;
        var auth = TestAuth.User(scene.User);
        var apple = await RegisterAsync(scene.Client, auth, ClientCatalogueValues.StorePolicyApple);
        var other = await RegisterAsync(scene.Client, auth, storePolicy: null);
        var url = $"/requests/{scene.RequestId}";

        using var plain = await SendAsync(scene.Client, HttpMethod.Get, url, auth);
        using var german = await SendAsync(scene.Client, HttpMethod.Get, url, auth, apple, "de");
        var tag = german.Headers.ETag!;
        using var repeat = await SendAsync(scene.Client, HttpMethod.Get, url, auth, apple, "de", tag);
        using var english = await SendAsync(scene.Client, HttpMethod.Get, url, auth, apple, "en", tag);
        using var otherCatalogue = await SendAsync(scene.Client, HttpMethod.Get, url, auth, other, "de", tag);
        using var plainTag = await SendAsync(scene.Client, HttpMethod.Get, url, auth, apple, "de", plain.Headers.ETag);

        Assert.Equal(HttpStatusCode.OK, german.StatusCode);
        Assert.Equal(["Accept-Language", "Snugshelf-Catalogue"], german.Headers.Vary);
        Assert.Equal((true, true), (german.Headers.CacheControl!.Private, german.Headers.CacheControl.NoCache));
        Assert.Equal((HttpStatusCode.NotModified, tag.Tag), (repeat.StatusCode, repeat.Headers.ETag!.Tag));
        Assert.Equal(["Accept-Language", "Snugshelf-Catalogue"], repeat.Headers.Vary);
        Assert.Equal(HttpStatusCode.OK, english.StatusCode);
        Assert.Equal("Requested", (await JsonAsync(english))["labels"]!["status"]!.GetValue<string>());
        Assert.Equal(HttpStatusCode.OK, otherCatalogue.StatusCode);
        Assert.Equal("Gesendet", (await JsonAsync(otherCatalogue))["labels"]!["status"]!.GetValue<string>());
        Assert.Equal(HttpStatusCode.OK, plainTag.StatusCode);
        Assert.Equal(4, new[] { plain, german, english, otherCatalogue }.Select(r => r.Headers.ETag!.Tag).Distinct().Count());
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task An_unknown_hash_answers_409_only_on_enriched_operations(DatabaseKind kind)
    {
        var scene = await StartAsync(kind, postgres);
        await using var rig = scene.Rig;
        var auth = TestAuth.User(scene.User);
        var unknown = new string('c', 64);

        using var german = await SendAsync(scene.Client, HttpMethod.Get, "/requests", auth, unknown, "de");
        using var english = await SendAsync(scene.Client, HttpMethod.Get, "/requests", auth, unknown, "en");
        using var write = await SendAsync(scene.Client, HttpMethod.Post, "/requests", auth, unknown, content: Body(new { kind = "movie", catalogueId = "tmdb:550" }));

        var problem = await JsonAsync(german, HttpStatusCode.Conflict);
        Assert.Equal((ClientCatalogueProblems.CatalogueUnknown, "Der Server kennt den Katalog der App nicht mehr. Die App meldet ihn neu an, versuch es dann noch einmal."),
            (problem["code"]!.GetValue<string>(), problem["detail"]!.GetValue<string>()));
        Assert.Equal("The server no longer knows the catalogue of the app. The app registers it again, then try once more.",
            (await JsonAsync(english, HttpStatusCode.Conflict))["detail"]!.GetValue<string>());
        Assert.Equal((HttpStatusCode.Conflict, ClientCatalogueProblems.CatalogueUnknown), await RequestRig.ProblemAsync(write));
        Assert.Single(await scene.Rig.RowsAsync());

        // Every other operation ignores the header.
        foreach (var (method, url, body, withAuth) in new (HttpMethod, string, object?, bool)[]
        {
            (HttpMethod.Post, "/auth/refresh", new { refreshToken = "nope" }, false),
            (HttpMethod.Get, $"/images/{Guid.NewGuid()}", null, true),
            (HttpMethod.Get, "/users/me", null, true),
            (HttpMethod.Get, "/requests/options?kind=movie", null, true),
        })
        {
            using var without = await SendAsync(scene.Client, method, url, withAuth ? auth : null, content: body is null ? null : Body(body));
            using var with = await SendAsync(scene.Client, method, url, withAuth ? auth : null, unknown, content: body is null ? null : Body(body));
            Assert.Equal((url, without.StatusCode, await ComparableAsync(without)), (url, with.StatusCode, await ComparableAsync(with)));
        }
        using var events = new HttpRequestMessage(HttpMethod.Get, "/api/v1/events");
        events.Headers.Authorization = auth;
        events.Headers.Add(ClientCatalogueContext.HeaderName, unknown);
        using var stream = await scene.Client.SendAsync(events, HttpCompletionOption.ResponseHeadersRead, Ct);
        Assert.Equal((HttpStatusCode.OK, "text/event-stream"), (stream.StatusCode, stream.Content.Headers.ContentType!.MediaType));
    }

    [GeneratedRegex(@"\b(sonarr|radarr|arr)\b|download", RegexOptions.IgnoreCase)]
    private static partial Regex Banned();

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Apple_quality_state_on_discover_person_titles_wishes_and_recommendations(DatabaseKind kind)
    {
        var scene = await StartAsync(kind, postgres);
        await using var rig = scene.Rig;
        var auth = TestAuth.User(scene.User);
        var apple = await RegisterAsync(scene.Client, auth, ClientCatalogueValues.StorePolicyApple);
        var friend = await scene.Rig.UserAsync("bob");
        using (var sent = await scene.Rig.AsUserAsync(friend, HttpMethod.Post, "/recommendations", new { kind = "movie", catalogueId = "tmdb:603", userIds = new[] { scene.User } }))
            Assert.Equal(HttpStatusCode.OK, sent.StatusCode);

        var answers = new Dictionary<string, (JsonNode Plain, JsonNode Apple)>(StringComparer.Ordinal);
        foreach (var url in new[] { "/discover?category=movies&list=popular", $"/people/{scene.PersonId}/titles", "/discover/watchlist", "/recommendations" })
            answers[url] = (await JsonAsync(await SendAsync(scene.Client, HttpMethod.Get, url, auth)),
                            await JsonAsync(await SendAsync(scene.Client, HttpMethod.Get, url, auth, apple, "en")));

        static JsonNode Entry(string url, JsonNode answer) => url switch
        {
            "/discover?category=movies&list=popular" => answer["items"]![0]!,
            "/recommendations" => answer[0]!["title"]!,
            _ => answer.AsArray().Single(e => e!["catalogueId"]!.GetValue<string>() == "tmdb:603")!,
        };
        foreach (var (url, (plain, appleAnswer)) in answers)
        {
            var before = Entry(url, plain)["availability"]!["uhd"]!;
            var after = Entry(url, appleAnswer);
            Assert.Equal((url, "downloading", 0.4), (url, before["state"]!.GetValue<string>(), before["progress"]!.GetValue<double>()));
            Assert.Equal((url, "requested", (JsonNode?)null, "Requested in 4K", "discover/movie/tmdb:603"),
                (url, after["availability"]!["uhd"]!["state"]!.GetValue<string>(), after["availability"]!["uhd"]!["progress"],
                 after["labels"]!["availability"]!.GetValue<string>(), after["view"]!["route"]!.GetValue<string>()));
            Assert.DoesNotContain(Labels(appleAnswer), l => Banned().IsMatch(l));
        }
    }

    private static StringContent Body(object body) => new(JsonSerializer.Serialize(body), MediaTypeHeaderValue.Parse("application/json"));

    /// <summary>The body, or only the <c>code</c> of a problem (its <c>traceId</c> differs per request).</summary>
    private static async Task<string> ComparableAsync(HttpResponseMessage response)
    {
        var text = await response.Content.ReadAsStringAsync(Ct);
        return response.Content.Headers.ContentType?.MediaType == "application/problem+json"
            ? JsonNode.Parse(text)!["code"]!.GetValue<string>()
            : text;
    }
}
