using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Snugshelf.Core.Data;
using Snugshelf.Core.Libraries;
using Snugshelf.Core.Metadata;
using Snugshelf.IntegrationTests.Addons;
using Snugshelf.IntegrationTests.Database;
using Snugshelf.IntegrationTests.Metadata;
using Snugshelf.IntegrationTests.Postgres;
using Snugshelf.Server.Tests;

namespace Snugshelf.IntegrationTests.Libraries;

/// <summary>
/// A refused library setting names its form field (VIEWS.md 4.5, D173 "Settings fields"): <c>POST /libraries</c> answers
/// <c>errors["settings.&lt;key&gt;"]</c> with the field text in the request language, for a core validator
/// (<c>EpisodeOrdering</c>, its site text), a built-in contract validator (<c>DefaultAgeRating</c> of clips, the
/// <c>item.setting_invalid</c> default) and an addon type (<c>shelfColor</c> of <c>books</c> as sent, the addon's
/// translation). SQLite only: the validators read no rows.
/// </summary>
public sealed class LibrarySettingsFieldErrorTests(PostgresFixture postgres)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private sealed record Refusal(HttpStatusCode Status, string Code, string? Detail, IReadOnlyDictionary<string, string> Errors);

    private static async Task<Refusal> CreateAsync(ItemHost host, string type, object settings, string language)
    {
        var request = new HttpRequestMessage(HttpMethod.Post, "/api/v1/libraries")
        {
            Content = JsonContent.Create(new { name = "Refused", type, folders = new[] { host.Folder(type) }, settings }),
        };
        request.Headers.Authorization = TestAuth.Admin(host.AdminId);
        request.Headers.AcceptLanguage.ParseAdd(language);
        var response = await host.Client.SendAsync(request, Ct);
        var body = JsonDocument.Parse(await response.Content.ReadAsStringAsync(Ct)).RootElement;
        var errors = body.TryGetProperty("errors", out var map)
            ? map.EnumerateObject().ToDictionary(p => p.Name, p => p.Value.GetString()!, StringComparer.Ordinal)
            : new Dictionary<string, string>(StringComparer.Ordinal);
        return new Refusal(response.StatusCode, body.GetProperty("code").GetString()!,
            body.TryGetProperty("detail", out var detail) ? detail.GetString() : null, errors);
    }

    [Fact]
    public async Task A_core_validator_answers_its_site_text_under_the_prefixed_settings_key()
    {
        await using var host = await ItemHost.StartAsync(DatabaseKind.Sqlite, postgres);

        var german = await CreateAsync(host, LibraryTypeNames.Movies, new { episodeOrdering = "file" }, "de");
        var english = await CreateAsync(host, LibraryTypeNames.Movies, new { episodeOrdering = "file" }, "en");

        const string GermanText = "Die Episodenordnung ist eine Einstellung von Serien. Entferne sie hier.";
        const string EnglishText = "The episode ordering is a setting of shows. Remove it here.";
        Assert.Equal((HttpStatusCode.BadRequest, ItemErrors.SettingInvalid, GermanText), (german.Status, german.Code, german.Detail));
        Assert.Equal(new Dictionary<string, string> { ["settings.EpisodeOrdering"] = GermanText }, german.Errors);
        Assert.Equal(EnglishText, english.Detail);
        Assert.Equal(new Dictionary<string, string> { ["settings.EpisodeOrdering"] = EnglishText }, english.Errors);
    }

    [Fact]
    public async Task A_built_in_contract_validator_answers_the_setting_invalid_default_under_the_prefixed_settings_key()
    {
        await using var host = await ItemHost.StartAsync(DatabaseKind.Sqlite, postgres);

        var german = await CreateAsync(host, LibraryTypeNames.Clips, new { defaultAgeRating = 7 }, "de");
        var english = await CreateAsync(host, LibraryTypeNames.Clips, new { defaultAgeRating = 7 }, "en");

        const string GermanText = "Diese Einstellung ist ungültig. Prüf den Wert und versuch es noch einmal.";
        const string EnglishText = "This setting is not valid. Check the value and try again.";
        Assert.Equal((HttpStatusCode.BadRequest, ItemErrors.SettingInvalid, GermanText), (german.Status, german.Code, german.Detail));
        Assert.Equal(new Dictionary<string, string> { ["settings.DefaultAgeRating"] = GermanText }, german.Errors);
        Assert.Equal(new Dictionary<string, string> { ["settings.DefaultAgeRating"] = EnglishText }, english.Errors);
    }

    [Fact]
    public async Task An_addon_type_answers_the_addon_translation_under_the_key_as_sent()
    {
        await using var host = await AddonFixtures.StartWithAsync(DatabaseKind.Sqlite, postgres, AddonFixture.Library);

        var german = await CreateAsync(host, "books", new { shelfColor = new string('r', 21) }, "de");
        var english = await CreateAsync(host, "books", new { shelfColor = new string('r', 21) }, "en");

        Assert.Equal((HttpStatusCode.BadRequest, "org.example.books.shelf_color_invalid", "Eine Regalfarbe hat höchstens 20 Zeichen."),
            (german.Status, german.Code, german.Detail));
        Assert.Equal(new Dictionary<string, string> { ["settings.shelfColor"] = "Eine Regalfarbe hat höchstens 20 Zeichen." }, german.Errors);
        Assert.Equal(new Dictionary<string, string> { ["settings.shelfColor"] = "A shelf colour has at most 20 characters." }, english.Errors);
    }
}
