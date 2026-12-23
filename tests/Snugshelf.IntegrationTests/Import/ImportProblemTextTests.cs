using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Snugshelf.Core.Data;
using Snugshelf.Import;
using Snugshelf.Import.SelfImport;
using Snugshelf.IntegrationTests.Import.Sources;
using Snugshelf.IntegrationTests.Metadata;
using Snugshelf.IntegrationTests.Postgres;
using Snugshelf.Server.Tests;

namespace Snugshelf.IntegrationTests.Import;

/// <summary>
/// Server-localized <c>detail</c> of the import, self-import and Plex problems (VIEWS.md 9.3, D173): site keys with arguments
/// and default texts in German and English by <c>User.Locale</c> (which wins over <c>Accept-Language</c>) and by
/// <c>Accept-Language</c>; admin wording for a source outage, user wording in the self-import; the batch match keeps its
/// <c>errors</c> list. The English <c>title</c> stays. SQLite only: the texts do not depend on the provider.
/// </summary>
public sealed class ImportProblemTextTests(PostgresFixture postgres)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private sealed record Problem(HttpStatusCode Status, string Code, string Title, string? Detail, JsonElement Body);

    private static async Task<Problem> SendAsync(ImportHarness h, HttpMethod method, string url, string language, object? body = null, Guid? userId = null)
    {
        var request = new HttpRequestMessage(method, "/api/v1" + url) { Content = body is null ? null : JsonContent.Create(body, options: ItemHost.Json) };
        request.Headers.Authorization = userId is { } id ? TestAuth.User(id) : TestAuth.Admin(h.Host.AdminId);
        request.Headers.AcceptLanguage.ParseAdd(language);
        var response = await h.Host.Client.SendAsync(request, Ct);
        var root = JsonDocument.Parse(await response.Content.ReadAsStringAsync(Ct)).RootElement.Clone();
        return new Problem(response.StatusCode, root.GetProperty("code").GetString()!, root.GetProperty("title").GetString()!,
            root.TryGetProperty("detail", out var detail) ? detail.GetString() : null, root);
    }

    private static async Task SetLocaleAsync(ImportHarness h, Guid userId, string? locale)
    {
        await using var db = await h.Host.ContextAsync();
        await db.Users.Where(u => u.Id == userId).ExecuteUpdateAsync(s => s.SetProperty(u => u.Locale, locale), Ct);
    }

    private static object Create(string type, string name, int? maxImportAgeHours = null) =>
        new { type, name, url = "http://fake.invalid:32400/", token = "fake-token", maxImportAgeHours };

    [Fact]
    public async Task A_site_key_with_an_argument_follows_the_user_locale_before_the_header()
    {
        await using var h = await SourcesHarness.StartSourcesAsync(DatabaseKind.Sqlite, postgres);
        var tooLong = Create(FakeWatchHistorySource.Type, new string('x', 201));

        await SetLocaleAsync(h, h.Host.AdminId, "de");
        var german = await SendAsync(h, HttpMethod.Post, "/import/sources", "en", tooLong);
        await SetLocaleAsync(h, h.Host.AdminId, "en");
        var english = await SendAsync(h, HttpMethod.Post, "/import/sources", "de", tooLong);

        Assert.Equal((HttpStatusCode.BadRequest, ImportErrors.NameInvalid, "The name needs 1 to 200 characters.",
            "Der Name der Import-Quelle braucht 1 bis 200 Zeichen. Gib einen passenden Namen ein."), (german.Status, german.Code, german.Title, german.Detail));
        Assert.Equal("The name of the import source needs 1 to 200 characters. Enter a fitting name.", english.Detail);
    }

    [Fact]
    public async Task A_request_invalid_site_key_with_arguments_follows_the_header_without_a_user_locale()
    {
        await using var h = await SourcesHarness.StartSourcesAsync(DatabaseKind.Sqlite, postgres);
        var tooOld = Create(FakeWatchHistorySource.Type, "Second", maxImportAgeHours: 721);

        var german = await SendAsync(h, HttpMethod.Post, "/import/sources", "de-DE,en;q=0.5", tooOld);
        var english = await SendAsync(h, HttpMethod.Put, $"/import/sources/{h.SourceId}", "en-GB", new { maxImportAgeHours = 0 });

        Assert.Equal((HttpStatusCode.BadRequest, "request.invalid", "maxImportAgeHours is 1 to 720.",
            "Das Höchstalter für den Import liegt zwischen 1 und 720 Stunden. Gib einen Wert in diesem Bereich ein."),
            (german.Status, german.Code, german.Title, german.Detail));
        Assert.Equal((HttpStatusCode.BadRequest, "request.invalid", "The maximum import age is 1 to 720 hours. Enter a value in this range."),
            (english.Status, english.Code, english.Detail));
    }

    [Fact]
    public async Task A_default_text_follows_the_header_and_the_user_locale()
    {
        await using var h = await SourcesHarness.StartSourcesAsync(DatabaseKind.Sqlite, postgres);
        var url = $"/import/sources/{Guid.CreateVersion7()}";

        var byHeaderGerman = await SendAsync(h, HttpMethod.Get, url, "de");
        var byHeaderEnglish = await SendAsync(h, HttpMethod.Get, url, "en");
        await SetLocaleAsync(h, h.Host.AdminId, "de");
        var byLocaleGerman = await SendAsync(h, HttpMethod.Get, url, "en");

        Assert.Equal((HttpStatusCode.NotFound, ImportErrors.SourceNotFound, "Import source not found.", "Diese Import-Quelle gibt es nicht. Lade die Seite neu."),
            (byHeaderGerman.Status, byHeaderGerman.Code, byHeaderGerman.Title, byHeaderGerman.Detail));
        Assert.Equal("This import source does not exist. Reload the page.", byHeaderEnglish.Detail);
        Assert.Equal("Diese Import-Quelle gibt es nicht. Lade die Seite neu.", byLocaleGerman.Detail);
    }

    [Fact]
    public async Task A_rejected_token_answers_the_admin_wording_and_never_the_source_message()
    {
        await using var h = await SourcesHarness.StartSourcesAsync(DatabaseKind.Sqlite, postgres);

        var german = await SendAsync(h, HttpMethod.Post, "/import/sources", "de", Create(DeniedWatchHistorySource.Type, "Denied"));
        var english = await SendAsync(h, HttpMethod.Post, "/import/sources", "en", Create(DeniedWatchHistorySource.Type, "Denied"));

        Assert.Equal((HttpStatusCode.BadRequest, ImportErrors.SourceUnauthorized, "The source rejected the token.",
            "Die Quelle lehnt die Zugangsdaten ab. Prüfe das Token."), (german.Status, german.Code, german.Title, german.Detail));
        Assert.Equal("The source rejects the credentials. Check the token.", english.Detail);
    }

    [Fact]
    public async Task The_self_import_answers_user_texts_by_locale_and_header()
    {
        await using var h = await SourcesHarness.StartSourcesAsync(DatabaseKind.Sqlite, postgres);
        var user = await h.AddUserAsync("Mia", h.LibraryId);

        var parts = await SendAsync(h, HttpMethod.Post, "/self-import/plex/jobs", "de", new { parts = Array.Empty<string>(), session = "s" }, user);
        var expiredEnglish = await SendAsync(h, HttpMethod.Get, "/self-import/plex/sessions/gone/servers", "en", userId: user);
        var unknownEnglish = await SendAsync(h, HttpMethod.Post, "/self-import/nope/pins", "en", userId: user);
        await SetLocaleAsync(h, user, "de");
        var expiredGerman = await SendAsync(h, HttpMethod.Get, "/self-import/plex/sessions/gone/servers", "en", userId: user);

        Assert.Equal((HttpStatusCode.BadRequest, "request.invalid", "Choose at least one part.", "Wähl mindestens einen Teil aus, den du importieren möchtest."),
            (parts.Status, parts.Code, parts.Title, parts.Detail));
        Assert.Equal((HttpStatusCode.BadRequest, SelfImportErrors.TokenExpired, "The sign-in expired; sign in again.", "The sign-in has expired. Sign in again."),
            (expiredEnglish.Status, expiredEnglish.Code, expiredEnglish.Title, expiredEnglish.Detail));
        Assert.Equal("Die Anmeldung ist abgelaufen. Melde dich erneut an.", expiredGerman.Detail);
        Assert.Equal((HttpStatusCode.NotFound, ImportErrors.SourceTypeUnknown, "This server offers no such import."),
            (unknownEnglish.Status, unknownEnglish.Code, unknownEnglish.Detail));
    }

    [Fact]
    public async Task The_batch_match_keeps_its_errors_list_beside_the_localized_detail()
    {
        await using var h = await SourcesHarness.StartSourcesAsync(DatabaseKind.Sqlite, postgres);
        var unknown = Guid.CreateVersion7();
        var single = new { items = new[] { new { sourceItemId = unknown, itemId = (Guid?)null } } };
        var two = new { items = new[] { new { sourceItemId = unknown, itemId = (Guid?)null }, new { sourceItemId = Guid.CreateVersion7(), itemId = (Guid?)null } } };

        var german = await SendAsync(h, HttpMethod.Post, $"/import/sources/{h.SourceId}/items/match", "de", single);
        var english = await SendAsync(h, HttpMethod.Post, $"/import/sources/{h.SourceId}/items/match", "en", single);
        var englishTwo = await SendAsync(h, HttpMethod.Post, $"/import/sources/{h.SourceId}/items/match", "en", two);

        Assert.Equal((HttpStatusCode.BadRequest, ImportErrors.BatchInvalid, "Some assignments are invalid, none was applied.",
            "Eine Zuordnung ist ungültig, keine wurde übernommen. Prüfe die markierten Einträge."),
            (german.Status, german.Code, german.Title, german.Detail));
        Assert.Equal("One assignment is invalid, none was applied. Check the marked entries.", english.Detail);
        Assert.Equal("2 assignments are invalid, none was applied. Check the marked entries.", englishTwo.Detail);
        Assert.Equal($$"""[{"sourceItemId":"{{unknown}}","code":"import.source_item_not_found"}]""", english.Body.GetProperty("errors").GetRawText());
    }
}
