using System.Net;
using System.Text.Json;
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
}
