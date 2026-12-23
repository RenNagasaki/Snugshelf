using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Snugshelf.Core.Data;
using Snugshelf.IntegrationTests.Database;
using Snugshelf.IntegrationTests.Metadata;
using Snugshelf.IntegrationTests.Postgres;
using Snugshelf.Server.Tests;

namespace Snugshelf.IntegrationTests.Users;

/// <summary>
/// Server-localized problems of users, own settings, avatars, appearance, server settings and restart (D173, VIEWS.md
/// 4.5 and 9.3): the <c>detail</c> of a site key with an argument and of a default in German and English by
/// <c>User.Locale</c> and by <c>Accept-Language</c>, and the <c>errors</c> of every own-settings submit target keyed by the
/// body path its form field uses. Both providers.
/// </summary>
public sealed class UserProblemTextTests(PostgresFixture postgres)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private sealed record Problem(HttpStatusCode Status, string? Code, string? Detail, IReadOnlyDictionary<string, string> Errors);

    private static async Task<Guid> UserAsync(ItemHost host, string? locale)
    {
        var id = await host.AddUserAsync();
        await using var db = await host.ContextAsync();
        await db.Users.Where(u => u.Id == id).ExecuteUpdateAsync(u => u.SetProperty(x => x.Locale, locale), Ct);
        return id;
    }

    private static async Task<Problem> SendAsync(ItemHost host, HttpMethod method, string path, HttpContent? content, Guid? user = null, string? language = null)
    {
        using var request = new HttpRequestMessage(method, "/api/v1" + path) { Content = content };
        request.Headers.Authorization = user is { } id ? TestAuth.User(id) : TestAuth.Admin(host.AdminId);
        if (language is not null)
            request.Headers.AcceptLanguage.ParseAdd(language);
        using var response = await host.Client.SendAsync(request, Ct);
        var body = JsonDocument.Parse(await response.Content.ReadAsStringAsync(Ct)).RootElement;
        string? Read(string name) => body.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;
        var errors = body.TryGetProperty("errors", out var map) && map.ValueKind == JsonValueKind.Object
            ? map.EnumerateObject().ToDictionary(p => p.Name, p => p.Value.GetString()!, StringComparer.Ordinal)
            : new Dictionary<string, string>(StringComparer.Ordinal);
        return new Problem(response.StatusCode, Read("code"), Read("detail"), errors);
    }

    private static Task<Problem> PutJsonAsync(ItemHost host, string path, string json, Guid? user = null, string? language = null) =>
        SendAsync(host, HttpMethod.Put, path, new StringContent(json, Encoding.UTF8, "application/json"), user, language);

    private static Task<Problem> UploadTextAsAvatarAsync(ItemHost host, Guid user, string? language = null) =>
        SendAsync(host, HttpMethod.Put, "/users/me/avatar",
            new MultipartFormDataContent { { new ByteArrayContent("not a picture"u8.ToArray()), "file", "upload" } }, user, language);

    private static string TooManyCarouselLibraries => JsonSerializer.Serialize(new { mode = "newest", libraryIds = Enumerable.Range(0, 51).Select(_ => Guid.NewGuid()) });

    private const string CarouselCountDe = "Das Karussell zieht aus höchstens 50 Fächern. Wähl weniger aus.";
    private const string CarouselCountEn = "The carousel draws from at most 50 sections. Choose fewer.";
    private const string UnsupportedTypeDe = "Diese Datei ist kein GIF-, PNG- oder JPEG-Bild. Wähl ein anderes Bild.";
    private const string UnsupportedTypeEn = "This file is not a GIF, PNG or JPEG image. Choose another picture.";

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task A_site_key_with_an_argument_follows_the_user_language_before_the_header(DatabaseKind kind)
    {
        await using var host = await ItemHost.StartAsync(kind, postgres);
        var german = await UserAsync(host, "de");
        var english = await UserAsync(host, "en");
        var unset = await UserAsync(host, null);

        var byLocale = await PutJsonAsync(host, "/users/me/home-carousel", TooManyCarouselLibraries, german);
        var localeBeatsHeader = await PutJsonAsync(host, "/users/me/home-carousel", TooManyCarouselLibraries, english, "de");
        var headerGerman = await PutJsonAsync(host, "/users/me/home-carousel", TooManyCarouselLibraries, unset, "de");
        var headerEnglish = await PutJsonAsync(host, "/users/me/home-carousel", TooManyCarouselLibraries, unset, "en");

        Assert.Equal((HttpStatusCode.BadRequest, "request.invalid", CarouselCountDe), (byLocale.Status, byLocale.Code, byLocale.Detail));
        Assert.Equal(CarouselCountEn, localeBeatsHeader.Detail);
        Assert.Equal(CarouselCountDe, headerGerman.Detail);
        Assert.Equal(CarouselCountEn, headerEnglish.Detail);
        Assert.Equal(new Dictionary<string, string> { ["libraryIds"] = CarouselCountEn }, headerEnglish.Errors);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task A_default_text_follows_the_user_language_before_the_header(DatabaseKind kind)
    {
        await using var host = await ItemHost.StartAsync(kind, postgres);
        var german = await UserAsync(host, "de");
        var english = await UserAsync(host, "en");
        var unset = await UserAsync(host, null);

        var byLocale = await UploadTextAsAvatarAsync(host, german);
        var localeBeatsHeader = await UploadTextAsAvatarAsync(host, english, "de");
        var headerGerman = await UploadTextAsAvatarAsync(host, unset, "de");
        var headerEnglish = await UploadTextAsAvatarAsync(host, unset, "en");

        Assert.Equal((HttpStatusCode.UnsupportedMediaType, "avatar.unsupported_type", UnsupportedTypeDe), (byLocale.Status, byLocale.Code, byLocale.Detail));
        Assert.Equal(UnsupportedTypeEn, localeBeatsHeader.Detail);
        Assert.Equal(UnsupportedTypeDe, headerGerman.Detail);
        Assert.Equal(UnsupportedTypeEn, headerEnglish.Detail);
        Assert.Empty(headerEnglish.Errors);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task An_anonymous_default_text_follows_the_header(DatabaseKind kind)
    {
        await using var host = await ItemHost.StartAsync(kind, postgres);
        foreach (var (language, expected) in new[] { ("de", "Dieses Bild gibt es nicht mehr. Lade die Seite neu."), ("en", "This picture no longer exists. Reload the page.") })
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, $"/api/v1/users/{Guid.NewGuid()}/avatar?v=1&st=x");
            request.Headers.AcceptLanguage.ParseAdd(language);
            using var response = await host.Client.SendAsync(request, Ct);
            var body = JsonDocument.Parse(await response.Content.ReadAsStringAsync(Ct)).RootElement;
            Assert.Equal((HttpStatusCode.NotFound, "avatar.not_found", expected),
                (response.StatusCode, body.GetProperty("code").GetString(), body.GetProperty("detail").GetString()));
        }
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task UpdateOwnUser_names_every_refused_playback_preference(DatabaseKind kind)
    {
        await using var host = await ItemHost.StartAsync(kind, postgres);
        var user = await UserAsync(host, "en");

        var problem = await PutJsonAsync(host, "/users/me",
            """{ "playbackPrefs": { "audioLang": "klingon-x", "subtitleLang": "zz-unknown", "maxQuality": "8k" }, "themeMusic": true }""", user);

        Assert.Equal((HttpStatusCode.BadRequest, "request.invalid"), (problem.Status, problem.Code));
        Assert.Equal("The server does not know this audio language. Choose another language.", problem.Detail);
        Assert.Equal(new Dictionary<string, string>
        {
            ["playbackPrefs.audioLang"] = "The server does not know this audio language. Choose another language.",
            ["playbackPrefs.subtitleLang"] = "The server does not know this subtitle language. Choose another language.",
            ["playbackPrefs.maxQuality"] = "This quality does not exist. Choose another one.",
        }, problem.Errors);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task SetOwnHomeCarousel_names_the_mode_and_the_libraries(DatabaseKind kind)
    {
        await using var host = await ItemHost.StartAsync(kind, postgres);
        var user = await UserAsync(host, "de");

        var problem = await PutJsonAsync(host, "/users/me/home-carousel", JsonSerializer.Serialize(new { mode = "sometimes", libraryIds = new[] { Guid.NewGuid() } }), user);

        Assert.Equal((HttpStatusCode.BadRequest, "request.invalid"), (problem.Status, problem.Code));
        Assert.Equal(new Dictionary<string, string>
        {
            ["mode"] = "Diese Auswahl für das Karussell gibt es nicht. Wähl „Neueste“ oder „Zufällig“.",
            ["libraryIds"] = "Eines der gewählten Fächer kannst du nicht mehr auswählen. Lade die Seite neu und wähl noch einmal.",
        }, problem.Errors);
        Assert.Equal(problem.Errors["mode"], problem.Detail);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task SetOwnLanguage_names_the_language(DatabaseKind kind)
    {
        await using var host = await ItemHost.StartAsync(kind, postgres);
        var user = await UserAsync(host, null);

        var problem = await PutJsonAsync(host, "/users/me/language", """{ "language": "fr" }""", user, "en");

        Assert.Equal((HttpStatusCode.BadRequest, "request.invalid"), (problem.Status, problem.Code));
        Assert.Equal(new Dictionary<string, string> { ["language"] = "This language does not exist. Choose German, English or the server language." }, problem.Errors);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task SetOwnThemeLanguage_names_the_missing_choice(DatabaseKind kind)
    {
        await using var host = await ItemHost.StartAsync(kind, postgres);
        var user = await UserAsync(host, "de");

        var problem = await PutJsonAsync(host, "/users/me/theme-language", "{}", user);

        Assert.Equal((HttpStatusCode.BadRequest, "request.invalid"), (problem.Status, problem.Code));
        const string expected = "Die Auswahl für die Titelmusik fehlt. Schalte sie ein oder aus und speichere noch einmal.";
        Assert.Equal(new Dictionary<string, string> { ["ownLanguage"] = expected }, problem.Errors);
        Assert.Equal(expected, problem.Detail);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task SetOwnHomeShelves_names_the_shelves(DatabaseKind kind)
    {
        await using var host = await ItemHost.StartAsync(kind, postgres);
        var user = await UserAsync(host, "en");

        var problem = await PutJsonAsync(host, "/users/me/home-shelves",
            """{ "shelves": [ { "key": "featured", "on": true }, { "key": "featured", "on": false } ] }""", user);

        Assert.Equal((HttpStatusCode.BadRequest, "request.invalid"), (problem.Status, problem.Code));
        Assert.Equal(new Dictionary<string, string> { ["shelves"] = "A shelf is in the list twice. Reload the page and try again." }, problem.Errors);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task SetOwnSidebarOrder_names_the_order(DatabaseKind kind)
    {
        await using var host = await ItemHost.StartAsync(kind, postgres);
        var user = await UserAsync(host, "de");

        var problem = await PutJsonAsync(host, "/users/me/sidebar-order", JsonSerializer.Serialize(new { order = Enumerable.Range(0, 201).Select(i => $"k{i}") }), user);

        Assert.Equal((HttpStatusCode.BadRequest, "request.invalid"), (problem.Status, problem.Code));
        const string expected = "Die Seitenleiste fasst höchstens 200 Einträge. Lade die Seite neu und versuch es noch einmal.";
        Assert.Equal(new Dictionary<string, string> { ["order"] = expected }, problem.Errors);
        Assert.Equal(expected, problem.Detail);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Admin_sites_answer_their_site_texts_with_arguments(DatabaseKind kind)
    {
        await using var host = await ItemHost.StartAsync(kind, postgres);
        var target = await UserAsync(host, null);

        var maxAge = await SendAsync(host, HttpMethod.Patch, $"/users/{target}",
            new StringContent("""{ "maxAge": 7 }""", Encoding.UTF8, "application/json"), language: "de");
        var volume = await PutJsonAsync(host, "/server-settings", """{ "metadataLanguage": "de", "themeVolume": 101 }""", language: "en");
        var accent = await PutJsonAsync(host, "/appearance",
            """{ "accent": "neon", "mode": "dark", "corners": "round", "headings": "serif", "serverName": null, "homeHero": true }""", language: "de");
        var restart = await SendAsync(host, HttpMethod.Post, "/admin/restart", new StringContent("{}", Encoding.UTF8, "application/json"), language: "en");

        Assert.Equal((HttpStatusCode.BadRequest, "request.invalid", "Diese Altersfreigabe gibt es nicht. Erlaubt sind 0, 6, 12, 16, 18."),
            (maxAge.Status, maxAge.Code, maxAge.Detail));
        Assert.Equal((HttpStatusCode.BadRequest, "request.invalid", "The theme music volume is between 0 and 100. Choose a value in this range."),
            (volume.Status, volume.Code, volume.Detail));
        Assert.Equal((HttpStatusCode.BadRequest, "request.invalid", "Die Akzentfarbe „neon“ gibt es nicht. Wähl eine aus der Liste."),
            (accent.Status, accent.Code, accent.Detail));
        Assert.Equal((HttpStatusCode.BadRequest, "request.invalid", "Your password is missing for the restart. Enter it and try again."),
            (restart.Status, restart.Code, restart.Detail));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Restart_with_a_wrong_password_answers_the_confirmation_text(DatabaseKind kind)
    {
        await using var host = await ItemHost.StartAsync(kind, postgres);

        var german = await SendAsync(host, HttpMethod.Post, "/admin/restart",
            new StringContent("""{ "password": "not-the-password" }""", Encoding.UTF8, "application/json"), language: "de");
        var english = await SendAsync(host, HttpMethod.Post, "/admin/restart",
            new StringContent("""{ "password": "not-the-password" }""", Encoding.UTF8, "application/json"), language: "en");

        Assert.Equal((HttpStatusCode.Forbidden, "auth.invalid_credentials", "Das Passwort stimmt nicht. Gib zur Bestätigung dein eigenes Passwort ein."),
            (german.Status, german.Code, german.Detail));
        Assert.Equal((HttpStatusCode.Forbidden, "auth.invalid_credentials", "The password is wrong. Enter your own password to confirm."),
            (english.Status, english.Code, english.Detail));
    }
}
