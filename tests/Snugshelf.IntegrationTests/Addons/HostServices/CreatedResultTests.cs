using System.Globalization;
using System.Net;
using System.Text.Json.Nodes;
using Snugshelf.Addons.Abstractions;
using Snugshelf.Addons.Abstractions.Building;
using Snugshelf.Addons.Abstractions.Http;
using Snugshelf.Core.Data;
using Snugshelf.IntegrationTests.Database;
using Snugshelf.IntegrationTests.Metadata;
using Snugshelf.IntegrationTests.Postgres;

namespace Snugshelf.IntegrationTests.Addons.HostServices;

/// <summary><c>AddonResult.Created</c> (contract 1.10.0) over HTTP: 201, the value as JSON and <c>Location</c> below the base path.</summary>
public sealed class CreatedResultTests(PostgresFixture postgres)
{
    private const string AddonId = LoaderContributionTests.AddonId;
    private const string PathRule = "A server path starts with one '/'";
    private const string AsciiRule = "The path of a redirect or a created resource has to be percent-encoded outside ASCII.";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Theory]
    [InlineData(DatabaseKind.Postgres, null, "")]
    [InlineData(DatabaseKind.Sqlite, null, "")]
    [InlineData(DatabaseKind.Postgres, "/media/", "/media")]
    [InlineData(DatabaseKind.Sqlite, "/media/", "/media")]
    public async Task A_created_resource_answers_201_with_its_location_below_the_base_path(DatabaseKind kind, string? baseUrl, string basePath)
    {
        await using var host = await StartAsync(kind, baseUrl);

        using var response = await CreateAsync(host, "/api/v1/shelves/7?name=%C3%A4");

        Assert.Equal((HttpStatusCode.Created, basePath + "/api/v1/shelves/7?name=%C3%A4"),
            (response.StatusCode, Assert.Single(response.Headers.GetValues("Location"))));
        Assert.Equal("application/json", response.Content.Headers.ContentType?.MediaType);
        Assert.Equal("""{"shelfId":7,"name":"Krimi"}""", await response.Content.ReadAsStringAsync(Ct));
    }

    [Theory]
    [InlineData(DatabaseKind.Postgres, "//example.org/shelves/7", PathRule)]
    [InlineData(DatabaseKind.Sqlite, "//example.org/shelves/7", PathRule)]
    [InlineData(DatabaseKind.Postgres, "shelves/7", PathRule)]
    [InlineData(DatabaseKind.Sqlite, "shelves/7", PathRule)]
    [InlineData(DatabaseKind.Postgres, "/shelves/\u00e4", AsciiRule)]
    [InlineData(DatabaseKind.Sqlite, "/shelves/\u00e4", AsciiRule)]
    public async Task An_invalid_path_is_a_reported_failure_of_the_addon_without_a_location(DatabaseKind kind, string path, string reason)
    {
        await using var host = await StartAsync(kind, null);

        using var response = await CreateAsync(host, path);

        var problem = JsonNode.Parse(await response.Content.ReadAsStringAsync(Ct))!;
        Assert.Equal((HttpStatusCode.InternalServerError, "server.internal_error", AddonId),
            (response.StatusCode, (string?)problem["code"], (string?)problem["addonId"]));
        Assert.Null(response.Headers.Location);
        var reported = Assert.Single(host.Host.Logs.Events, e => e.Exception is not null
            && e.RenderMessage(CultureInfo.InvariantCulture).Contains(AddonId, StringComparison.Ordinal));
        Assert.StartsWith(reason, reported.Exception!.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("")]
    [InlineData("shelves/7")]
    [InlineData("//host/shelves/7")]
    [InlineData("https://host/shelves/7")]
    [InlineData("/shelves\\7")]
    [InlineData("/shelves/7\r\nSet-Cookie: x=1")]
    public void Created_refuses_anything_but_a_path_of_this_server(string path) =>
        Assert.Equal("path", Assert.Throws<ArgumentException>(() => AddonResult.Created(path, new { Id = 7 })).ParamName);

    [Fact]
    public void Created_refuses_a_missing_path_or_value()
    {
        Assert.Equal("path", Assert.Throws<ArgumentNullException>(() => AddonResult.Created(null!, new { Id = 7 })).ParamName);
        Assert.Equal("value", Assert.Throws<ArgumentNullException>(() => AddonResult.Created("/shelves/7", null!)).ParamName);
    }

    private async Task<ItemHost> StartAsync(DatabaseKind kind, string? baseUrl)
    {
        var (db, _) = await LoaderContributionTests.InstallCaseAsync(postgres, kind, typeof(CreatedCaseAddon),
            new JsonObject { ["endpoints"] = new JsonArray("POST shelves") },
            new Dictionary<string, string>(), ">=1.8 <2");
        return await AddonFixtures.StartAsync(db, settings: ("Http:BaseUrl", baseUrl));
    }

    private static Task<HttpResponseMessage> CreateAsync(ItemHost host, string path) =>
        host.AddonAsync(HttpMethod.Post, AddonId, "shelves?path=" + Uri.EscapeDataString(path));
}

/// <summary>Answers <c>POST shelves?path=</c> with a created shelf at that path.</summary>
public sealed class CreatedCaseAddon : IAddon
{
    public void Configure(IAddonBuilder builder)
    {
        ArgumentNullException.ThrowIfNull(builder);
        builder.MapPost("shelves", AddonEndpointPolicy.Admin, AddonRateLimit.Api,
            request => Task.FromResult(AddonResult.Created(request.GetQuery("path")!, new CreatedShelf(7, "Krimi"))))
            .Produces<CreatedShelf>(201);
    }
}

public sealed record CreatedShelf(int ShelfId, string Name);
