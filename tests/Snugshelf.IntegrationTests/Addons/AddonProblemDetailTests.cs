using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Snugshelf.Core.Data;
using Snugshelf.IntegrationTests.Database;
using Snugshelf.IntegrationTests.Metadata;
using Snugshelf.IntegrationTests.Postgres;
using Snugshelf.Server.Tests;

namespace Snugshelf.IntegrationTests.Addons;

/// <summary>
/// Server-localized core problems of the addon sites (D173, VIEWS.md 9.3): the default text of an addon code and the
/// site keys of the addon admin and endpoint sites in German and English, by <c>User.Locale</c> and by
/// <c>Accept-Language</c>; the addon id travels in <c>addonId</c>, never in <c>detail</c>. Both providers.
/// </summary>
public sealed class AddonProblemDetailTests(PostgresFixture postgres)
{
    private const string Unknown = "org.example.unknown";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private sealed record Problem(HttpStatusCode Status, string? Code, string? AddonId, string? Detail);

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task An_unknown_addon_answers_the_default_text_in_the_user_locale_or_the_header_language_with_the_id_in_addonId(DatabaseKind kind)
    {
        await using var host = await AddonFixtures.StartWithAsync(kind, postgres, AddonFixture.Full);

        var english = await SendAsync(host, HttpMethod.Get, $"/addons/{Unknown}/openapi.json", "en");
        var german = await SendAsync(host, HttpMethod.Put, $"/addons/{Unknown}/enabled", "de", JsonContent.Create(new { enabled = true }));
        await SetAdminLocaleAsync(host, "de");
        var byLocale = await SendAsync(host, HttpMethod.Get, $"/addons/{Unknown}/openapi.json", "en");

        Assert.Equal(new Problem(HttpStatusCode.NotFound, "addon.not_found", Unknown, "This addon does not exist or is not loaded. Reload the page."), english);
        Assert.Equal(new Problem(HttpStatusCode.NotFound, "addon.not_found", Unknown, "Dieses Addon gibt es nicht oder es ist nicht geladen. Lade die Seite neu."), german);
        Assert.Equal(german, byLocale);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task A_missing_enabled_value_answers_its_site_text(DatabaseKind kind)
    {
        await using var host = await AddonFixtures.StartWithAsync(kind, postgres, AddonFixture.Full);
        var path = $"/addons/{AddonFixture.Full.Id}/enabled";

        var english = await SendAsync(host, HttpMethod.Put, path, "en", JsonContent.Create(new { }));
        await SetAdminLocaleAsync(host, "de");
        var german = await SendAsync(host, HttpMethod.Put, path, "en", JsonContent.Create(new { }));

        Assert.Equal(new Problem(HttpStatusCode.BadRequest, "request.invalid", null,
            "The request does not say whether the addon is enabled. Update the app."), english);
        Assert.Equal(new Problem(HttpStatusCode.BadRequest, "request.invalid", null,
            "In der Anfrage fehlt, ob das Addon aktiviert sein soll. Aktualisiere die App."), german);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task A_body_an_addon_endpoint_cannot_read_answers_its_site_text_without_the_parser_message(DatabaseKind kind)
    {
        await using var host = await AddonFixtures.StartWithAsync(kind, postgres, AddonFixture.Full);
        var path = $"/addons/{AddonFixture.Full.Id}/store/global/k";

        var german = await SendAsync(host, HttpMethod.Put, path, "de", Broken());
        var english = await SendAsync(host, HttpMethod.Put, path, "en-GB", Broken());

        Assert.Equal(new Problem(HttpStatusCode.BadRequest, "request.invalid", null,
            "Die App hat Daten geschickt, die dieses Addon nicht lesen kann. Aktualisiere die App oder das Addon."), german);
        Assert.Equal(new Problem(HttpStatusCode.BadRequest, "request.invalid", null,
            "The app sent data this addon cannot read. Update the app or the addon."), english);
    }

    private static StringContent Broken() => new("{\"value\": nope", Encoding.UTF8, "application/json");

    private static async Task SetAdminLocaleAsync(ItemHost host, string locale)
    {
        await using var context = await host.ContextAsync();
        Assert.Equal(1, await context.Users.Where(u => u.Id == host.AdminId).ExecuteUpdateAsync(s => s.SetProperty(u => u.Locale, locale), Ct));
    }

    private static async Task<Problem> SendAsync(ItemHost host, HttpMethod method, string path, string language, HttpContent? content = null)
    {
        using var request = new HttpRequestMessage(method, "/api/v1" + path) { Content = content };
        request.Headers.Authorization = TestAuth.Admin(host.AdminId);
        request.Headers.AcceptLanguage.ParseAdd(language);
        using var response = await host.Client.SendAsync(request, Ct);
        var body = JsonDocument.Parse(await response.Content.ReadAsStringAsync(Ct)).RootElement;
        string? Text(string name) => body.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;
        return new Problem(response.StatusCode, Text("code"), Text("addonId"), Text("detail"));
    }
}
