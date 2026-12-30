using System.Net;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using Snugshelf.Core.Data;
using Snugshelf.IntegrationTests.Database;
using Snugshelf.IntegrationTests.Metadata;
using Snugshelf.IntegrationTests.Postgres;
using Snugshelf.Server.Tests;

namespace Snugshelf.IntegrationTests.Addons;

/// <summary>
/// Localized addon problems (ADDONS.md 5.5, VIEWS.md 9.3, plan m8-ext-library-types T4): a problem the Library fixture
/// answers without <c>detail</c> gets its <c>problems.&lt;code&gt;</c> translation in the request language, English for a
/// language the server does not speak, and no <c>detail</c> when the addon has no text for the code. Both providers.
/// </summary>
public sealed class AddonProblemTextTests(PostgresFixture postgres)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static async Task<(HttpStatusCode Status, string? Code, string? Title, string? Detail)> ProblemAsync(
        ItemHost host, HttpMethod method, string path, string language)
    {
        using var request = new HttpRequestMessage(method, $"/api/v1/addons/{AddonFixture.Library.Id}/{path}");
        request.Headers.Authorization = TestAuth.Admin(host.AdminId);
        request.Headers.AcceptLanguage.ParseAdd(language);
        using var response = await host.Client.SendAsync(request, Ct);
        var problem = JsonDocument.Parse(await response.Content.ReadAsStringAsync(Ct)).RootElement;
        string? Text(string name) => problem.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;
        return (response.StatusCode, Text("code"), Text("title"), Text("detail"));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task A_problem_without_detail_takes_the_addon_translation_of_its_code(DatabaseKind kind)
    {
        await using var host = await AddonFixtures.StartWithAsync(kind, postgres, AddonFixture.Library);

        Assert.Equal((HttpStatusCode.Conflict, "org.example.books.shelf_full", "Conflict", "Das Regal ist voll."),
            await ProblemAsync(host, HttpMethod.Post, "books/shelf", "de"));
        Assert.Equal((HttpStatusCode.Conflict, "org.example.books.shelf_full", "Conflict", "The shelf is full."),
            await ProblemAsync(host, HttpMethod.Post, "books/shelf", "en"));
        Assert.Equal((HttpStatusCode.Conflict, "org.example.books.shelf_full", "Conflict", "The shelf is full."),
            await ProblemAsync(host, HttpMethod.Post, "books/shelf", "fr"));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task A_code_without_a_translation_keeps_the_detail_absent(DatabaseKind kind)
    {
        await using var host = await AddonFixtures.StartWithAsync(kind, postgres, AddonFixture.Library);

        Assert.Equal((HttpStatusCode.NotFound, "org.example.books.not_found", "Not Found", (string?)null),
            await ProblemAsync(host, HttpMethod.Get, "books/not-a-guid/details", "de"));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Problems_without_an_attached_addon_text_keep_their_whole_body(DatabaseKind kind)
    {
        await using var host = await AddonFixtures.StartWithAsync(kind, postgres, AddonFixture.Library);
        var addon = $"/addons/{AddonFixture.Library.Id}/books";

        Assert.Equal("""{"type":"https://tools.ietf.org/html/rfc9110#section-15.5.10","title":"Conflict","status":409,"detail":"Das Regal ist voll.","code":"org.example.books.shelf_full"}""",
            await BodyAsync(host, HttpMethod.Post, addon + "/shelf"));
        Assert.Equal("""{"type":"https://tools.ietf.org/html/rfc9110#section-15.5.5","title":"Not Found","status":404,"code":"org.example.books.not_found"}""",
            await BodyAsync(host, HttpMethod.Get, addon + "/not-a-guid/details"));
        Assert.Equal("""{"type":"https://tools.ietf.org/html/rfc9110#section-15.5.5","title":"Request not found.","status":404,"detail":"Diese Anfrage gibt es nicht mehr. Lade die Seite neu.","code":"media_request.not_found"}""",
            await BodyAsync(host, HttpMethod.Get, $"/requests/{Guid.NewGuid()}"));
    }

    /// <summary>The German body without its <c>traceId</c>.</summary>
    private static async Task<string> BodyAsync(ItemHost host, HttpMethod method, string path)
    {
        using var request = new HttpRequestMessage(method, "/api/v1" + path);
        request.Headers.Authorization = TestAuth.Admin(host.AdminId);
        request.Headers.AcceptLanguage.ParseAdd("de");
        using var response = await host.Client.SendAsync(request, Ct);
        var body = JsonNode.Parse(await response.Content.ReadAsStringAsync(Ct))!.AsObject();
        body.Remove("traceId");
        return body.ToJsonString(new JsonSerializerOptions { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping });
    }
}
