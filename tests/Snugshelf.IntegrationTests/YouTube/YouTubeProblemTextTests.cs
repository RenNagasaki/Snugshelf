using System.Net;
using System.Text;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Snugshelf.Core.Data;
using Snugshelf.IntegrationTests.Database;
using Snugshelf.IntegrationTests.Metadata;
using Snugshelf.IntegrationTests.Postgres;
using Snugshelf.Server.Tests;
using static Snugshelf.IntegrationTests.YouTube.YouTubeHosts;

namespace Snugshelf.IntegrationTests.YouTube;

/// <summary>
/// Server-localized problems of the YouTube library (D173, VIEWS.md 9.3): the <c>detail</c> of a site key with an argument
/// and of a default in German and English by <c>User.Locale</c> and by <c>Accept-Language</c>, and the admin settings text
/// with its two limits. Both providers.
/// </summary>
public sealed class YouTubeProblemTextTests(PostgresFixture postgres)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private const string LimitDe = "Die App hat mehr als 100 Videos auf einmal angefragt. Aktualisiere die App.";
    private const string LimitEn = "The app asked for more than 100 videos at once. Update the app.";
    private const string NotLinkedDe = "Verknüpfe zuerst dein YouTube-Konto.";
    private const string NotLinkedEn = "Link your YouTube account first.";

    private sealed record Problem(HttpStatusCode Status, string? Code, string? Detail);

    private static async Task<Guid> UserWithLocaleAsync(ItemHost host, Guid library, string? locale)
    {
        var user = await UserAsync(host, library);
        await using var db = await host.ContextAsync();
        await db.Users.Where(u => u.Id == user).ExecuteUpdateAsync(u => u.SetProperty(x => x.Locale, locale), Ct);
        return user;
    }

    private static async Task<Problem> SendAsync(ItemHost host, HttpMethod method, string path, object? body, Guid? user, string? language = null)
    {
        using var request = new HttpRequestMessage(method, "/api/v1" + path)
        {
            Content = body is null ? null : new StringContent(JsonSerializer.Serialize(body), Encoding.UTF8, "application/json"),
        };
        request.Headers.Authorization = user is { } id ? TestAuth.User(id) : TestAuth.Admin(host.AdminId);
        if (language is not null)
            request.Headers.AcceptLanguage.ParseAdd(language);
        using var response = await host.Client.SendAsync(request, Ct);
        var root = JsonDocument.Parse(await response.Content.ReadAsStringAsync(Ct)).RootElement;
        string? Read(string name) => root.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;
        return new Problem(response.StatusCode, Read("code"), Read("detail"));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task A_site_key_with_an_argument_follows_the_user_language_before_the_header(DatabaseKind kind)
    {
        await using var host = await StartAsync(kind, postgres, new FakeYouTube(), Clock());
        var library = (await CreateLibraryAsync(host)).Id;
        var german = await UserWithLocaleAsync(host, library, "de");
        var english = await UserWithLocaleAsync(host, library, "en");
        var unset = await UserWithLocaleAsync(host, library, null);
        var videos = $"/youtube/libraries/{library}/videos?limit=101";

        var byLocale = await SendAsync(host, HttpMethod.Get, videos, null, german, "en");
        var localeBeatsHeader = await SendAsync(host, HttpMethod.Get, videos, null, english, "de");
        var headerGerman = await SendAsync(host, HttpMethod.Get, videos, null, unset, "de");
        var headerEnglish = await SendAsync(host, HttpMethod.Get, videos, null, unset, "en");
        var position = await SendAsync(host, HttpMethod.Put, $"/youtube/libraries/{library}/videos/{Video(1)}/state", new { positionSeconds = -1 }, english);

        Assert.Equal(new Problem(HttpStatusCode.BadRequest, "youtube.cursor_invalid", LimitDe), byLocale);
        Assert.Equal(LimitEn, localeBeatsHeader.Detail);
        Assert.Equal(LimitDe, headerGerman.Detail);
        Assert.Equal(LimitEn, headerEnglish.Detail);
        Assert.Equal(new Problem(HttpStatusCode.BadRequest, "youtube.state_invalid",
            "The app sent no watched state or a position outside 0 to 604800 seconds. Update the app."), position);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task A_default_text_follows_the_user_language_before_the_header(DatabaseKind kind)
    {
        await using var host = await StartAsync(kind, postgres, new FakeYouTube(), Clock());
        var library = (await CreateLibraryAsync(host)).Id;
        var german = await UserWithLocaleAsync(host, library, "de");
        var english = await UserWithLocaleAsync(host, library, "en");
        var unset = await UserWithLocaleAsync(host, library, null);

        var byLocale = await SendAsync(host, HttpMethod.Delete, "/youtube/account", null, german, "en");
        var localeBeatsHeader = await SendAsync(host, HttpMethod.Delete, "/youtube/account", null, english, "de");
        var headerGerman = await SendAsync(host, HttpMethod.Delete, "/youtube/account", null, unset, "de");
        var headerEnglish = await SendAsync(host, HttpMethod.Delete, "/youtube/account", null, unset, "en");

        Assert.Equal(new Problem(HttpStatusCode.NotFound, "youtube.not_linked", NotLinkedDe), byLocale);
        Assert.Equal(NotLinkedEn, localeBeatsHeader.Detail);
        Assert.Equal(NotLinkedDe, headerGerman.Detail);
        Assert.Equal(NotLinkedEn, headerEnglish.Detail);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Invalid_client_settings_name_both_limits_and_never_echo_the_secret(DatabaseKind kind)
    {
        await using var host = await StartAsync(kind, postgres, new FakeYouTube(), Clock());
        var body = new { clientId = "id with space", clientSecret = "s3cr3t value" };

        var german = await SendAsync(host, HttpMethod.Put, "/youtube/settings", body, null, "de");
        var english = await SendAsync(host, HttpMethod.Put, "/youtube/settings", body, null, "en");

        Assert.Equal(new Problem(HttpStatusCode.BadRequest, "youtube.settings_invalid",
            "Die Werte dürfen keine Leer- oder Steuerzeichen enthalten. Die Client-ID hat höchstens 300 Zeichen, das Client-Secret höchstens 500. "
            + "Kopiere sie noch einmal aus der Google Cloud Console."), german);
        Assert.Equal("The values must not contain spaces or control characters. The client ID takes at most 300 characters, the client secret at most 500. "
            + "Copy them again from the Google Cloud Console.", english.Detail);
    }
}
