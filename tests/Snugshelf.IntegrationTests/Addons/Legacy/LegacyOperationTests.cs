using System.Net;
using System.Text;
using System.Text.Json.Nodes;
using Snugshelf.Core.Data;
using Snugshelf.Core.Entities;
using Snugshelf.IntegrationTests.Addons.FirstParty;
using Snugshelf.IntegrationTests.Database;
using Snugshelf.IntegrationTests.Metadata;
using Snugshelf.IntegrationTests.Postgres;
using Snugshelf.Server.Addons;
using Snugshelf.Server.Tests;
using static Snugshelf.IntegrationTests.Views.Enrichment.EnrichmentRequests;

namespace Snugshelf.IntegrationTests.Addons.Legacy;

/// <summary>
/// Operations of the server answered by the FirstParty fixture (contract 1.8.0): results, enrichment, problem codes and
/// texts, the bound body, the caller and URLs, and the answers while the addon is absent. Both providers.
/// </summary>
public sealed class LegacyOperationTests(PostgresFixture postgres)
{
    private static readonly Guid Shelf = Guid.Parse("11111111-2222-3333-4444-555555555555");
    private static readonly string ShelfPath = $"/fixture/shelf/{Shelf}";

    private static readonly (HttpMethod Method, string Path)[] SignedIn =
    [
        (HttpMethod.Get, ShelfPath), (HttpMethod.Put, ShelfPath), (HttpMethod.Delete, ShelfPath), (HttpMethod.Get, "/fixture/problem?code=shelf_full"),
    ];

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private sealed record Problem(HttpStatusCode Status, string? Code, string? AddonId, string? Detail);

    private static async Task<Problem> ProblemAsync(HttpResponseMessage response)
    {
        Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);
        var body = JsonNode.Parse(await response.Content.ReadAsStringAsync(Ct))!;
        return new Problem(response.StatusCode, (string?)body["code"], (string?)body["addonId"], (string?)body["detail"]);
    }

    private static async Task<Problem> ProblemAsync(ItemHost host, string path, string language) =>
        await ProblemAsync(await SendAsync(host.Client, HttpMethod.Get, path, TestAuth.Admin(host.AdminId), language: language));

    private static StringContent Json(string text) => new(text, Encoding.UTF8, "application/json");

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task A_json_answer_is_enriched_only_with_a_catalogue_and_no_content_answers_204(DatabaseKind kind)
    {
        await using var host = await FixtureEndpoints.StartAsync(kind, postgres);
        var user = await host.AddUserAsync();
        var auth = TestAuth.User(user);
        var catalogue = await RegisterAsync(host.Client, auth, storePolicy: null);

        var plain = await JsonAsync(await SendAsync(host.Client, HttpMethod.Get, ShelfPath + "?entryCount=3", auth, language: "de"));
        using var enrichedResponse = await SendAsync(host.Client, HttpMethod.Get, ShelfPath + "?entryCount=3", auth, catalogue, "en");
        var enriched = await JsonAsync(enrichedResponse);
        using var unchanged = await SendAsync(host.Client, HttpMethod.Get, ShelfPath + "?entryCount=3", auth, catalogue, "en", enrichedResponse.Headers.ETag);
        using var cleared = await SendAsync(host.Client, HttpMethod.Delete, ShelfPath, auth, catalogue);

        Assert.Equal($$"""{"id":"{{Shelf}}","name":"de {{user}} False","entryCount":3}""", plain.ToJsonString());
        Assert.Equal(("3 titles", "playlist/" + Shelf), ((string?)enriched["labels"]!["subtitle"], (string?)enriched["view"]!["route"]));
        Assert.Equal(("en " + user + " False", 3), ((string?)enriched["name"], (int?)enriched["entryCount"]));
        Assert.Equal(HttpStatusCode.NotModified, unchanged.StatusCode);
        Assert.Equal((HttpStatusCode.NoContent, ""), (cleared.StatusCode, await cleared.Content.ReadAsStringAsync(Ct)));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task A_code_with_a_core_text_stays_without_prefix_and_every_other_code_gets_it_with_the_text_of_the_addon(DatabaseKind kind)
    {
        await using var host = await FixtureEndpoints.StartAsync(kind, postgres);
        const string own = FirstPartyHost.Id + ".shelf_full";
        Problem Conflict(string code, string? detail) => new(HttpStatusCode.Conflict, code, null, detail);

        Assert.Equal(Conflict("item.setting_invalid", "Diese Einstellung ist ungültig. Prüf den Wert und versuch es noch einmal."),
            await ProblemAsync(host, "/fixture/problem?code=item.setting_invalid", "de"));
        Assert.Equal(Conflict("item.setting_invalid", "This setting is not valid. Check the value and try again."),
            await ProblemAsync(host, "/fixture/problem?code=item.setting_invalid&variant=unknown", "en"));
        Assert.Equal(Conflict("logo.too_large", "The logo is larger than 5 MiB. Choose a smaller image."),
            await ProblemAsync(host, "/fixture/problem?code=logo.too_large&variant=file_size&max=5", "en"));
        Assert.Equal(Conflict("logo.too_large", "Das Logo ist größer als 5 MiB. Wähl ein kleineres Bild."),
            await ProblemAsync(host, "/fixture/problem?code=logo.too_large&variant=file_size&max=5", "de"));

        Assert.Equal(Conflict(own, "Das Regal ist voll."), await ProblemAsync(host, "/fixture/problem?code=shelf_full", "de"));
        Assert.Equal(Conflict(own, "In das Regal Krimi passen höchstens 3 Bücher."),
            await ProblemAsync(host, "/fixture/problem?code=shelf_full&variant=limit&name=Krimi&max=3", "de"));
        Assert.Equal(Conflict(own, "The shelf Crime holds at most 1 book."),
            await ProblemAsync(host, "/fixture/problem?code=shelf_full&variant=limit&name=Crime&max=1", "en"));
        Assert.Equal(Conflict(own, "The shelf is full."), await ProblemAsync(host, "/fixture/problem?code=shelf_full&variant=unknown&max=1", "en"));
        Assert.Equal(Conflict(FirstPartyHost.Id + ".no_text", null), await ProblemAsync(host, "/fixture/problem?code=no_text&variant=limit&max=1", "en"));

        const string endpoint = "/addons/" + FirstPartyHost.Id + "/problem";
        Assert.Equal(Conflict(FirstPartyHost.Id + ".item.setting_invalid", null), await ProblemAsync(host, endpoint + "?code=item.setting_invalid", "en"));
        Assert.Equal(Conflict(own, "The shelf Crime holds at most 2 books."),
            await ProblemAsync(host, endpoint + "?code=shelf_full&variant=limit&name=Crime&max=2", "en"));
    }

    [Theory]
    [InlineData(DatabaseKind.Postgres, "/fixture/problem?code=shelf_full")]
    [InlineData(DatabaseKind.Sqlite, "/fixture/problem?code=shelf_full")]
    [InlineData(DatabaseKind.Postgres, "/addons/snugshelf.fixture/problem?code=shelf_full")]
    [InlineData(DatabaseKind.Sqlite, "/addons/snugshelf.fixture/problem?code=shelf_full")]
    public async Task A_client_that_accepts_no_json_still_gets_the_status_and_code_of_a_problem(DatabaseKind kind, string path)
    {
        await using var host = await FixtureEndpoints.StartAsync(kind, postgres);
        using var request = new HttpRequestMessage(HttpMethod.Get, "/api/v1" + path);
        request.Headers.Authorization = TestAuth.Admin(host.AdminId);
        request.Headers.Accept.ParseAdd("text/html");

        var problem = await ProblemAsync(await host.Client.SendAsync(request, Ct));

        Assert.Equal((HttpStatusCode.Conflict, FirstPartyHost.Id + ".shelf_full"), (problem.Status, problem.Code));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task The_handler_reads_the_bound_body_an_empty_one_as_null_and_invalid_json_answers_like_the_youtube_bell(DatabaseKind kind)
    {
        await using var host = await FixtureEndpoints.StartAsync(kind, postgres);
        var auth = TestAuth.Admin(host.AdminId);
        Task<HttpResponseMessage> PutAsync(HttpContent? content) => SendAsync(host.Client, HttpMethod.Put, ShelfPath, auth, content: content);
        Task<HttpResponseMessage> BellAsync(HttpContent content) =>
            SendAsync(host.Client, HttpMethod.Put, $"/youtube/libraries/{Shelf}/channels/UC1/bell", auth, language: "en", content: content);

        Assert.Equal("""{"hasBody":true,"name":"Krimi","books":4,"readTwice":true}""",
            (await JsonAsync(await PutAsync(Json("""{ "name": "Krimi", "books": 4 }""")))).ToJsonString());
        const string none = """{"hasBody":false,"name":null,"books":null,"readTwice":true}""";
        Assert.Equal(none, (await JsonAsync(await PutAsync(null))).ToJsonString());
        Assert.Equal(none, (await JsonAsync(await PutAsync(Json("null")))).ToJsonString());

        foreach (var broken in new[] { "{ \"on\": nope", "[1" })
        {
            var expected = await ProblemAsync(await BellAsync(Json(broken)));
            Assert.Equal((HttpStatusCode.BadRequest, "request.invalid"), (expected.Status, expected.Code));
            Assert.Equal(expected, await ProblemAsync(await SendAsync(host.Client, HttpMethod.Put, ShelfPath, auth, language: "en", content: Json(broken))));
        }
    }

    [Theory]
    [InlineData(DatabaseKind.Postgres, null, "")]
    [InlineData(DatabaseKind.Sqlite, null, "")]
    [InlineData(DatabaseKind.Postgres, "/media/", "/media")]
    [InlineData(DatabaseKind.Sqlite, "/media/", "/media")]
    public async Task The_anonymous_callback_redirects_below_the_base_path_and_sees_no_caller(DatabaseKind kind, string? baseUrl, string basePath)
    {
        await using var host = await FixtureEndpoints.StartAsync(kind, postgres, ("Http:BaseUrl", baseUrl));

        using var redirect = await SendAsync(host.Client, HttpMethod.Get, "/fixture/callback?to=" + Uri.EscapeDataString("/account/fixture?name=%C3%A4&x=1"), null);
        var anonymous = await JsonAsync(await SendAsync(host.Client, HttpMethod.Get, "/fixture/callback", null));
        var signedIn = await JsonAsync(await SendAsync(host.Client, HttpMethod.Get, "/fixture/callback", TestAuth.User(Shelf)));
        var settings = await JsonAsync(await host.SendAsync(HttpMethod.Get, "/youtube/settings"));

        Assert.Equal((HttpStatusCode.Redirect, basePath + "/account/fixture?name=%C3%A4&x=1"),
            (redirect.StatusCode, Assert.Single(redirect.Headers.GetValues("Location"))));
        Assert.Null(anonymous["callerId"]);
        Assert.Equal("The caller is anonymous; check CallerId first.", (string?)anonymous["userIdRefusal"]);
        Assert.Equal((basePath, "http://localhost" + basePath + "/api/v1/fixture/callback"), ((string?)anonymous["basePath"], (string?)anonymous["absoluteUrl"]));
        Assert.Equal(((string?)settings["redirectUri"])!.Replace("/youtube/oauth/callback", "/fixture/callback", StringComparison.Ordinal), (string?)anonymous["absoluteUrl"]);
        Assert.Equal((Shelf.ToString(), null), ((string?)signedIn["callerId"], (string?)signedIn["userIdRefusal"]));
    }

    [Theory]
    [InlineData(DatabaseKind.Postgres, "/fixture/callback?to=%2F%2Fexample.org")]
    [InlineData(DatabaseKind.Sqlite, "/fixture/callback?to=%2F%2Fexample.org")]
    [InlineData(DatabaseKind.Postgres, "/fixture/callback?to=%2Faccount%2F%C3%A4")]
    [InlineData(DatabaseKind.Sqlite, "/fixture/callback?to=%2Faccount%2F%C3%A4")]
    [InlineData(DatabaseKind.Postgres, "/fixture/problem?code=logo.too_large&variant=file_size")]
    [InlineData(DatabaseKind.Sqlite, "/fixture/problem?code=logo.too_large&variant=file_size")]
    public async Task A_refused_redirect_or_a_missing_text_argument_is_a_reported_failure_of_the_addon(DatabaseKind kind, string path)
    {
        await using var host = await FixtureEndpoints.StartAsync(kind, postgres);

        using var response = await SendAsync(host.Client, HttpMethod.Get, path, TestAuth.Admin(host.AdminId), language: "en");

        Assert.Equal(new Problem(HttpStatusCode.InternalServerError, "server.internal_error", FirstPartyHost.Id, "An addon failed. Try again later or ask an admin."),
            await ProblemAsync(response));
        Assert.Null(response.Headers.Location);
        Assert.Contains(host.Host.Logs.RenderedWithProperties(), l => l.Contains(FirstPartyHost.Id, StringComparison.Ordinal)
            && l.Contains(path.Contains("callback", StringComparison.Ordinal) ? "operation fixtureCallback" : "operation getFixtureProblem", StringComparison.Ordinal));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Without_a_sign_in_only_the_anonymous_operation_answers(DatabaseKind kind)
    {
        await using var host = await FixtureEndpoints.StartAsync(kind, postgres);

        foreach (var (method, path) in SignedIn)
            Assert.Equal((HttpStatusCode.Unauthorized, "auth.unauthorized"), await ProblemAsync(await SendAsync(host.Client, method, path, null)) is var p ? (p.Status, p.Code) : default);
        Assert.Equal(HttpStatusCode.OK, (await SendAsync(host.Client, HttpMethod.Get, "/fixture/callback", null)).StatusCode);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task A_disabled_addon_keeps_answering_until_the_restart_then_its_operations_answer_404_or_their_own_answer(DatabaseKind kind)
    {
        var first = await FirstPartyHost.CreateAsync(kind, postgres);
        var bundle = FixtureEndpoints.Bundle(first, FixtureEndpoints.Ids);
        await first.StartOnceAsync(bundle, async running =>
        {
            Assert.Equal(HttpStatusCode.OK, (await running.SendAsync(HttpMethod.Put, $"/addons/{FirstPartyHost.Id}/enabled", new { enabled = false })).StatusCode);
            Assert.Equal(HttpStatusCode.OK, (await running.SendAsync(HttpMethod.Get, ShelfPath)).StatusCode);
            return 0;
        }, FixtureEndpoints.Declare);

        await using var host = await first.StartAsync(bundle, FixtureEndpoints.Declare, ("Http:BaseUrl", "/media"));

        Assert.Equal(AddonStatus.Disabled, (await first.StateAsync()).Status);
        foreach (var (method, path) in SignedIn)
        {
            Assert.Equal(new Problem(HttpStatusCode.NotFound, AddonErrors.NotFound, FirstPartyHost.Id, "This addon does not exist or is not loaded. Reload the page."),
                await ProblemAsync(await SendAsync(host.Client, method, path, TestAuth.Admin(host.AdminId), language: "en")));
        }
        using var callback = await SendAsync(host.Client, HttpMethod.Get, "/fixture/callback", null);
        Assert.Equal((HttpStatusCode.Redirect, "/media" + FixtureEndpoints.AbsentTarget), (callback.StatusCode, callback.Headers.Location?.OriginalString));
        Assert.DoesNotContain(host.Host.Logs.RenderedWithProperties(), l => l.Contains("does not answer the operation", StringComparison.Ordinal));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task A_loaded_addon_that_leaves_an_operation_out_logs_a_warning_and_that_operation_answers_404(DatabaseKind kind)
    {
        var first = await FirstPartyHost.CreateAsync(kind, postgres);
        await using var host = await first.StartAsync(FixtureEndpoints.Bundle(first, [.. FixtureEndpoints.Ids.Where(id => id != "getFixtureProblem")]), FixtureEndpoints.Declare);

        var warning = Assert.Single(host.Host.Logs.Events, e => e.MessageTemplate.Text.Contains("does not answer the operation", StringComparison.Ordinal));
        Assert.Equal(Serilog.Events.LogEventLevel.Warning, warning.Level);
        Assert.Contains("getFixtureProblem", warning.RenderMessage(System.Globalization.CultureInfo.InvariantCulture), StringComparison.Ordinal);
        Assert.Equal(AddonErrors.NotFound, (await ProblemAsync(host, "/fixture/problem?code=shelf_full", "en")).Code);
        Assert.Equal(HttpStatusCode.OK, (await host.SendAsync(HttpMethod.Get, ShelfPath)).StatusCode);
    }
}
