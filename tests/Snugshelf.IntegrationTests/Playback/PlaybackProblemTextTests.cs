using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Snugshelf.Core.Data;
using Snugshelf.IntegrationTests.Auth;
using Snugshelf.IntegrationTests.Database;
using Snugshelf.IntegrationTests.Postgres;
using Snugshelf.Server.Auth;
using static Snugshelf.IntegrationTests.Playback.Sessions.SessionKit;

namespace Snugshelf.IntegrationTests.Playback;

/// <summary>
/// Server-localized problems of playback and streaming (D173, VIEWS.md 9.3): the <c>detail</c> of a site key with an
/// argument and of a default in German and English by <c>User.Locale</c> and by <c>Accept-Language</c>, the refused media
/// request answered in the header language only, and the <c>errors</c> of the show track preferences. Both providers.
/// </summary>
public sealed class PlaybackProblemTextTests(PostgresFixture postgres)
{
    private sealed record Problem(HttpStatusCode Status, string? Code, string? Detail, IReadOnlyDictionary<string, string> Errors);

    private const string StreamsDe = "Du kannst höchstens 1 Wiedergabe gleichzeitig laufen lassen. Beende eine andere Wiedergabe und versuch es noch einmal.";
    private const string StreamsEn = "You can run at most 1 playback at the same time. Stop another playback and try again.";
    private const string NotFoundDe = "Diese Wiedergabe gibt es nicht mehr. Starte sie neu.";
    private const string NotFoundEn = "This playback no longer exists. Start it again.";

    private static async Task SetLocaleAsync(AuthHost host, Guid userId, string? locale)
    {
        await using var db = await host.DbAsync(Ct);
        await db.Users.Where(u => u.Id == userId).ExecuteUpdateAsync(u => u.SetProperty(x => x.Locale, locale), Ct);
    }

    private static async Task<Problem> SendAsync(AuthHost host, HttpMethod method, string path, AuthTokens tokens, string? language, object? body = null)
    {
        using var request = new HttpRequestMessage(method, path);
        if (body is not null)
            request.Content = JsonContent.Create(body, options: PlaybackHarness.Json);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", tokens.AccessToken);
        if (language is not null)
            request.Headers.AcceptLanguage.ParseAdd(language);
        using var response = await host.Client.SendAsync(request, Ct);
        var root = JsonDocument.Parse(await response.Content.ReadAsStringAsync(Ct)).RootElement;
        string? Read(string name) => root.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;
        var errors = root.TryGetProperty("errors", out var map) && map.ValueKind == JsonValueKind.Object
            ? map.EnumerateObject().ToDictionary(p => p.Name, p => p.Value.GetString()!, StringComparer.Ordinal)
            : new Dictionary<string, string>(StringComparer.Ordinal);
        return new Problem(response.StatusCode, Read("code"), Read("detail"), errors);
    }

    private static Task<Problem> DecideAsync(AuthHost host, AuthTokens tokens, object body, string? language) =>
        SendAsync(host, HttpMethod.Post, "/api/v1/playback/decide", tokens, language, body);

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task The_streams_limit_names_its_value_in_the_user_language_before_the_header(DatabaseKind kind)
    {
        var (host, admin) = await PlaybackHarness.StartAsync(kind, postgres, Ct);
        await using var _ = host;
        var media = await PlaybackHarness.AddMovieAsync(host, admin, Ct);
        await SetLimitsAsync(host, admin.UserId, maxStreams: 1);
        await DecideOkAsync(host, admin, media.ItemId);
        var phone = await NewDeviceAsync(host, PlaybackHarness.AdminName);
        var body = new { itemId = media.ItemId, deviceProfile = Profiles.Mkv };

        await SetLocaleAsync(host, admin.UserId, "de");
        var byLocale = await DecideAsync(host, phone, body, null);
        await SetLocaleAsync(host, admin.UserId, "en");
        var localeBeatsHeader = await DecideAsync(host, phone, body, "de");
        await SetLocaleAsync(host, admin.UserId, null);
        var headerGerman = await DecideAsync(host, phone, body, "de");
        var headerEnglish = await DecideAsync(host, phone, body, "en");

        Assert.Equal((HttpStatusCode.TooManyRequests, "playback.limit_reached", StreamsDe), (byLocale.Status, byLocale.Code, byLocale.Detail));
        Assert.Equal(StreamsEn, localeBeatsHeader.Detail);
        Assert.Equal(StreamsDe, headerGerman.Detail);
        Assert.Equal(StreamsEn, headerEnglish.Detail);
        Assert.Empty(headerEnglish.Errors);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task A_default_text_follows_the_user_language_before_the_header(DatabaseKind kind)
    {
        var (host, admin) = await PlaybackHarness.StartAsync(kind, postgres, Ct);
        await using var _ = host;
        var path = $"/api/v1/sessions/{Guid.NewGuid()}";

        await SetLocaleAsync(host, admin.UserId, "de");
        var byLocale = await SendAsync(host, HttpMethod.Get, path, admin, null);
        await SetLocaleAsync(host, admin.UserId, "en");
        var localeBeatsHeader = await SendAsync(host, HttpMethod.Get, path, admin, "de");
        await SetLocaleAsync(host, admin.UserId, null);
        var headerGerman = await SendAsync(host, HttpMethod.Get, path, admin, "de");
        var headerEnglish = await SendAsync(host, HttpMethod.Get, path, admin, "en");

        Assert.Equal((HttpStatusCode.NotFound, "playback.session_not_found", NotFoundDe), (byLocale.Status, byLocale.Code, byLocale.Detail));
        Assert.Equal(NotFoundEn, localeBeatsHeader.Detail);
        Assert.Equal(NotFoundDe, headerGerman.Detail);
        Assert.Equal(NotFoundEn, headerEnglish.Detail);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task A_refused_media_request_answers_in_the_header_language_even_for_a_signed_in_user_with_a_locale(DatabaseKind kind)
    {
        var (host, admin) = await PlaybackHarness.StartAsync(kind, postgres, Ct);
        await using var _ = host;
        var media = await PlaybackHarness.AddMovieAsync(host, admin, Ct);
        var started = await DecideOkAsync(host, admin, media.ItemId);
        using (var stop = await host.SendAsync(HttpMethod.Delete, $"/api/v1/sessions/{started.SessionId}", admin.AccessToken, Ct))
            Assert.Equal(HttpStatusCode.OK, stop.StatusCode);
        await SetLocaleAsync(host, admin.UserId, "de");

        var english = await SendAsync(host, HttpMethod.Get, "/" + started.StreamUrl, admin, "en");
        var german = await SendAsync(host, HttpMethod.Get, "/" + started.StreamUrl, admin, "de");

        Assert.Equal((HttpStatusCode.Unauthorized, "playback.session_ended", "This playback has ended. Start it again."),
            (english.Status, english.Code, english.Detail));
        Assert.Equal("Diese Wiedergabe ist beendet. Starte sie neu.", german.Detail);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task An_unknown_profile_container_is_named_in_the_detail(DatabaseKind kind)
    {
        var (host, admin) = await PlaybackHarness.StartAsync(kind, postgres, Ct);
        await using var _ = host;
        var body = new { itemId = Guid.NewGuid(), deviceProfile = new { containers = new[] { "mkv", "matroska,webm" } } };

        var german = await DecideAsync(host, admin, body, "de");
        var english = await DecideAsync(host, admin, body, "en");

        Assert.Equal((HttpStatusCode.BadRequest, "playback.profile_invalid",
                "Dein Gerät hat das unbekannte Dateiformat „matroska,webm“ gemeldet. Aktualisiere die App und versuch es noch einmal."),
            (german.Status, german.Code, german.Detail));
        Assert.Equal("Your device reported the unknown file format “matroska,webm”. Update the app and try again.", english.Detail);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task SetShowPlaybackPrefs_names_every_refused_field(DatabaseKind kind)
    {
        var (host, admin) = await PlaybackHarness.StartAsync(kind, postgres, Ct);
        await using var _ = host;

        var problem = await SendAsync(host, HttpMethod.Put, $"/api/v1/items/{Guid.NewGuid()}/playback-prefs", admin, "en",
            new { audioLang = "klingon-x", subtitleLang = "zz-unknown" });

        Assert.Equal((HttpStatusCode.BadRequest, "request.invalid"), (problem.Status, problem.Code));
        Assert.Equal(new Dictionary<string, string>
        {
            ["audioLang"] = "The server does not know this audio language. Choose another language for this show.",
            ["subtitleLang"] = "The server does not know this subtitle language. Choose another language for this show.",
        }, problem.Errors);
        Assert.Equal(problem.Errors["audioLang"], problem.Detail);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task A_movie_has_no_show_preferences(DatabaseKind kind)
    {
        var (host, admin) = await PlaybackHarness.StartAsync(kind, postgres, Ct);
        await using var _ = host;
        var media = await PlaybackHarness.AddMovieAsync(host, admin, Ct);

        var problem = await SendAsync(host, HttpMethod.Get, $"/api/v1/items/{media.ItemId}/playback-prefs", admin, "de");

        Assert.Equal((HttpStatusCode.BadRequest, "request.invalid", "Die Spurwahl wird nur für Serien gemerkt. Öffne die Serie und wähl dort die Spuren."),
            (problem.Status, problem.Code, problem.Detail));
    }
}
