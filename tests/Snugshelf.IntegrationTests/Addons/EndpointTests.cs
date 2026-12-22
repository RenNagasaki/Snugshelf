using System.Net;
using System.Net.Http.Headers;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Snugshelf.Core.Data;
using Snugshelf.IntegrationTests.Database;
using Snugshelf.IntegrationTests.Metadata;
using Snugshelf.IntegrationTests.Postgres;
using Snugshelf.Server.Addons;
using Snugshelf.Server.Addons.Registries;
using Snugshelf.Server.Tests;

namespace Snugshelf.IntegrationTests.Addons;

/// <summary>
/// The addon endpoints and their OpenAPI (plan <c>m8-addon-loader</c> T6, criterion "Endpoints"): the per-addon
/// document, the host document without addon endpoints, policies, prefixed problem codes and the image ETag. Both
/// providers.
/// </summary>
public sealed class EndpointTests(PostgresFixture postgres)
{
    private const string FullPrefix = "/api/v1/addons/org.example.full/";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private async Task<ItemHost> HostAsync(DatabaseKind kind)
    {
        var db = await TestDatabase.CreateAsync(kind, postgres, Ct);
        await AddonFixtures.InstallAsync(db, AddonFixture.Full);
        await AddonFixtures.InstallAsync(db, AddonFixture.Old, enabled: false);
        return await AddonFixtures.StartAsync(db);
    }

    private static async Task<JsonObject> DocumentAsync(HttpResponseMessage response)
    {
        Assert.True(response.StatusCode == HttpStatusCode.OK, $"{response.StatusCode}: {await response.Content.ReadAsStringAsync(Ct)}");
        return JsonNode.Parse(await response.Content.ReadAsStringAsync(Ct))!.AsObject();
    }

    private static List<string> PropertyNames(JsonNode? schema) => [.. schema!["properties"]!.AsObject().Select(p => p.Key)];

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task A_named_endpoint_carries_the_prefixed_operation_id_and_endpoint_name(DatabaseKind kind)
    {
        await using var host = await AddonFixtures.StartWithAsync(kind, postgres, AddonFixture.Library);
        const string prefix = "/api/v1/addons/org.example.books/";

        var document = await DocumentAsync(await host.SendAsync(HttpMethod.Get, "/addons/org.example.books/openapi.json"));

        var operations = document["paths"]!.AsObject()
            .SelectMany(p => p.Value!.AsObject().Select(o => (Operation: o.Key.ToUpperInvariant() + " " + p.Key[prefix.Length..], Id: o.Value!["operationId"]?.GetValue<string>())))
            .Where(o => o.Id is not null)
            .OrderBy(o => o.Operation, StringComparer.Ordinal);
        Assert.Equal([("GET books/{id}/details", (string?)"org.example.books:details"), ("POST books/notify", "org.example.books:notify")], operations);
        var names = host.Host.Services.GetRequiredService<EndpointDataSource>().Endpoints
            .Select(e => e.Metadata.GetMetadata<EndpointNameMetadata>()?.EndpointName)
            .Where(n => n?.StartsWith("org.example.books:", StringComparison.Ordinal) == true)
            .Order(StringComparer.Ordinal);
        Assert.Equal(["org.example.books:details", "org.example.books:notify"], names);
        var registry = host.Host.Services.GetRequiredService<AddonRegistry>();
        Assert.Equal(("org.example.books", "POST books/notify"),
            registry.FindOperation("org.example.books:notify") is var (addon, endpoint) ? (addon.Id, endpoint.ToString()) : default);
        Assert.Null(registry.FindOperation("org.example.books:shelf"));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task The_addon_document_describes_every_endpoint_with_its_schemas(DatabaseKind kind)
    {
        await using var host = await HostAsync(kind);

        var document = await DocumentAsync(await host.SendAsync(HttpMethod.Get, "/addons/org.example.full/openapi.json"));

        Assert.Equal("3.1.1", document["openapi"]!.GetValue<string>());
        Assert.Equal(("Full fixture", "1.2.0"), (document["info"]!["title"]!.GetValue<string>(), document["info"]!["version"]!.GetValue<string>()));
        var paths = document["paths"]!.AsObject();
        var operations = paths.SelectMany(p => p.Value!.AsObject().Select(o => o.Key.ToUpperInvariant() + " " + p.Key[FullPrefix.Length..])).Order().ToList();
        string[] expected =
        [
            "DELETE feeds/{feed}/entries/{entryId}", "DELETE secrets/{name}", "DELETE store/{scope}/{key}", "DELETE switches/{name}", "GET admin/ping", "GET counters", "GET image", "GET items",
            "GET libraries", "GET locks", "GET meta-calls", "GET problem", "GET secrets/{name}", "GET settings", "GET store/{scope}",
            "GET store/{scope}/{key}", "GET whoami", "POST audit", "POST events", "POST import/pins/{pinId}/confirm", "POST jobs", "POST locks/{suffix}", "POST meta-mode/{mode}",
            "POST notices", "POST services", "POST services/{id}/targets", "POST services/{id}/webhook-secret", "PUT feeds/{feed}", "PUT feeds/{feed}/entries/{entryId}", "PUT import/states", "PUT secrets/{name}", "PUT state",
            "PUT store/{scope}/{key}", "PUT switches/{name}",
        ];
        Assert.Equal(expected.Order(StringComparer.Ordinal), operations.Order(StringComparer.Ordinal));

        var put = paths[FullPrefix + "store/{scope}/{key}"]!["put"]!;
        Assert.Equal(["scope", "key"], put["parameters"]!.AsArray().Select(p => p!["name"]!.GetValue<string>()));
        Assert.All(put["parameters"]!.AsArray(), p => Assert.Equal(("path", true), (p!["in"]!.GetValue<string>(), p["required"]!.GetValue<bool>())));
        Assert.Equal(["value", "expectedVersion"], PropertyNames(put["requestBody"]!["content"]!["application/json"]!["schema"]));
        Assert.Equal(["version"], PropertyNames(put["responses"]!["200"]!["content"]!["application/json"]!["schema"]));
        Assert.Equal(("api", "api"), (put["x-snugshelf-policy"]!.GetValue<string>(), put["x-snugshelf-rate-limit"]!.GetValue<string>()));

        var jobs = paths[FullPrefix + "jobs"]!["post"]!;
        Assert.Equal(["202"], jobs["responses"]!.AsObject().Select(r => r.Key));
        Assert.Equal(["jobId"], PropertyNames(jobs["responses"]!["202"]!["content"]!["application/json"]!["schema"]));
        Assert.Equal("admin", jobs["x-snugshelf-policy"]!.GetValue<string>());
        Assert.Equal("interactive", paths[FullPrefix + "whoami"]!["get"]!["x-snugshelf-policy"]!.GetValue<string>());
        Assert.Equal("media", paths[FullPrefix + "image"]!["get"]!["x-snugshelf-rate-limit"]!.GetValue<string>());
        Assert.Equal(["default"], paths[FullPrefix + "notices"]!["post"]!["responses"]!.AsObject().Select(r => r.Key));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task The_addon_document_is_404_for_an_unknown_or_not_loaded_addon(DatabaseKind kind)
    {
        await using var host = await HostAsync(kind);

        var unknown = await host.SendAsync(HttpMethod.Get, "/addons/org.example.unknown/openapi.json");
        var disabled = await host.SendAsync(HttpMethod.Get, "/addons/org.example.old/openapi.json");

        Assert.Equal((HttpStatusCode.NotFound, AddonErrors.NotFound), (unknown.StatusCode, await ItemHost.CodeAsync(unknown)));
        Assert.Equal((HttpStatusCode.NotFound, AddonErrors.NotFound), (disabled.StatusCode, await ItemHost.CodeAsync(disabled)));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task The_host_document_has_the_addon_admin_routes_and_no_addon_endpoint(DatabaseKind kind)
    {
        await using var host = await HostAsync(kind);

        var document = await DocumentAsync(await host.Client.GetAsync(new Uri("/api/v1/openapi.json", UriKind.Relative), Ct));

        var paths = document["paths"]!.AsObject().Select(p => p.Key).ToList();
        Assert.Contains("/api/v1/addons", paths);
        Assert.Contains("/api/v1/addons/{id}/enabled", paths);
        Assert.Contains("/api/v1/addons/{id}/openapi.json", paths);
        Assert.Contains("/api/v1/admin/restart", paths);
        Assert.DoesNotContain(paths, p => p.StartsWith(FullPrefix, StringComparison.Ordinal));
        Assert.DoesNotContain("org.example", document.ToJsonString(), StringComparison.Ordinal);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task An_admin_endpoint_refuses_a_user_and_an_api_endpoint_serves_one(DatabaseKind kind)
    {
        await using var host = await HostAsync(kind);
        var user = await host.AddUserAsync();

        var adminAsUser = await host.FullAsync(HttpMethod.Get, "admin/ping", userId: user);
        var adminAsAdmin = await host.FullAsync(HttpMethod.Get, "admin/ping");
        var apiAsUser = await host.FullAsync(HttpMethod.Get, "settings", userId: user);

        Assert.Equal((HttpStatusCode.Forbidden, HttpStatusCode.OK, HttpStatusCode.OK), (adminAsUser.StatusCode, adminAsAdmin.StatusCode, apiAsUser.StatusCode));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task A_problem_of_the_addon_carries_its_id_as_prefix(DatabaseKind kind)
    {
        await using var host = await HostAsync(kind);

        var response = await host.FullAsync(HttpMethod.Get, "problem");

        Assert.Equal((418, "org.example.full.teapot"), ((int)response.StatusCode, await ItemHost.CodeAsync(response)));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task An_image_result_answers_304_on_a_matching_etag(DatabaseKind kind)
    {
        await using var host = await HostAsync(kind);

        var first = await host.FullAsync(HttpMethod.Get, "image");
        var tag = first.Headers.ETag;
        using var again = new HttpRequestMessage(HttpMethod.Get, FullPrefix + "image");
        again.Headers.Authorization = TestAuth.Admin(host.AdminId);
        again.Headers.IfNoneMatch.Add(tag!);
        var cached = await host.Client.SendAsync(again, Ct);
        using var other = new HttpRequestMessage(HttpMethod.Get, FullPrefix + "image");
        other.Headers.Authorization = TestAuth.Admin(host.AdminId);
        other.Headers.IfNoneMatch.Add(new EntityTagHeaderValue("\"other\""));
        var changed = await host.Client.SendAsync(other, Ct);

        Assert.Equal(HttpStatusCode.OK, first.StatusCode);
        Assert.Equal(await first.Content.ReadAsByteArrayAsync(Ct), await changed.Content.ReadAsByteArrayAsync(Ct));
        Assert.Equal((HttpStatusCode.NotModified, tag), (cached.StatusCode, cached.Headers.ETag));
        Assert.Equal(HttpStatusCode.OK, changed.StatusCode);
        Assert.Empty(await cached.Content.ReadAsByteArrayAsync(Ct));
    }
}
