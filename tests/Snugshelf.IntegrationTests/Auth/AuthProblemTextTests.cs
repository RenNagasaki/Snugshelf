using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Snugshelf.Core.Data;
using Snugshelf.Core.Entities;
using Snugshelf.IntegrationTests.Database;
using Snugshelf.IntegrationTests.Devices;
using Snugshelf.IntegrationTests.Http;
using Snugshelf.IntegrationTests.Postgres;
using Snugshelf.Server.Auth;
using Snugshelf.Server.Http;

namespace Snugshelf.IntegrationTests.Auth;

/// <summary>A problem answer as the client reads it: status, code, the localized <c>detail</c>, <c>Retry-After</c> and the body.</summary>
internal sealed record LocalizedProblem(HttpStatusCode Status, string? Code, string? Detail, string? RetryAfter, JsonElement Body)
{
    /// <summary><c>errors[field]</c>, or null without it.</summary>
    public string? Error(string field) =>
        Body.TryGetProperty("errors", out var errors) && errors.TryGetProperty(field, out var value) ? value.GetString() : null;
}

/// <summary>Requests with an <c>Accept-Language</c> header against an <see cref="AuthHost"/>.</summary>
internal static class LocalizedRequests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public static async Task<LocalizedProblem> SendAsync(this AuthHost host, HttpMethod method, string path, string language,
        string? accessToken = null, object? body = null, IPAddress? from = null)
    {
        using var request = new HttpRequestMessage(method, path);
        request.Headers.AcceptLanguage.ParseAdd(language);
        if (accessToken is not null)
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", accessToken);
        if (body is not null)
            request.Content = JsonContent.Create(body, options: AuthHost.Json);
        if (from is not null)
            ClientAddressFilter.SetOn(request, from);
        using var response = await host.Client.SendAsync(request, Ct);
        var text = await response.Content.ReadAsStringAsync(Ct);
        var json = text.Length == 0 ? default : JsonDocument.Parse(text).RootElement.Clone();
        string? Read(string name) => json.ValueKind == JsonValueKind.Object && json.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String
            ? value.GetString()
            : null;
        return new LocalizedProblem(response.StatusCode, Read("code"), Read("detail"),
            response.Headers.TryGetValues("Retry-After", out var values) ? values.Single() : null, json);
    }

    public static async Task SetLocaleAsync(this AuthHost host, Guid userId, string? locale)
    {
        await using var db = await host.DbAsync(Ct);
        await db.Users.Where(u => u.Id == userId).ExecuteUpdateAsync(u => u.SetProperty(x => x.Locale, locale), Ct);
    }
}

/// <summary>
/// Server-localized <c>detail</c> of the sign-in, password, token and API key problems (D173, VIEWS.md 9.3): site texts
/// with and without arguments and default texts, in German and English by <c>User.Locale</c> or <c>Accept-Language</c>.
/// Both providers.
/// </summary>
public sealed class AuthProblemTextTests(PostgresFixture postgres)
{
    private const string Password = "correct horse battery";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static (HttpStatusCode, string?, string?) Short(LocalizedProblem problem) => (problem.Status, problem.Code, problem.Detail);

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Wrong_sign_ins_get_the_default_and_the_throttle_names_its_seconds_in_the_header_language(DatabaseKind kind)
    {
        await using var host = await AuthHost.StartAsync(kind, postgres, Ct);
        await host.CreateUserAsync("alice", Password, UserRole.User, Ct);
        var wrong = new { username = "alice", password = "wrong password", deviceName = "Test", platform = "test" };

        Assert.Equal((HttpStatusCode.Unauthorized, ProblemCodes.InvalidCredentials, "Benutzername oder Passwort stimmen nicht. Prüf beides und versuch es noch einmal."),
            Short(await host.SendAsync(HttpMethod.Post, "/api/v1/auth/login", "de", body: wrong)));
        Assert.Equal((HttpStatusCode.Unauthorized, ProblemCodes.InvalidCredentials, "The user name or password is wrong. Check them and try again."),
            Short(await host.SendAsync(HttpMethod.Post, "/api/v1/auth/login", "en", body: wrong)));
        for (var i = 2; i < FailedAttemptThrottle.FreeAttempts + 1; i++)
            Assert.Equal(HttpStatusCode.Unauthorized, (await host.SendAsync(HttpMethod.Post, "/api/v1/auth/login", "en", body: wrong)).Status);

        var german = await host.SendAsync(HttpMethod.Post, "/api/v1/auth/login", "de", body: wrong);
        var english = await host.SendAsync(HttpMethod.Post, "/api/v1/auth/login", "en", body: wrong);

        Assert.Equal((HttpStatusCode.TooManyRequests, ProblemCodes.TooManyAttempts, "Zu viele Fehlversuche. Versuch es in 1 Sekunde noch einmal.", "1"),
            (german.Status, german.Code, german.Detail, german.RetryAfter));
        Assert.Equal((HttpStatusCode.TooManyRequests, ProblemCodes.TooManyAttempts, "Too many failed attempts. Try again in 1 second.", "1"),
            (english.Status, english.Code, english.Detail, english.RetryAfter));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task A_missing_password_names_what_is_missing(DatabaseKind kind)
    {
        await using var host = await AuthHost.StartAsync(kind, postgres, Ct);
        var missing = new { username = "alice", deviceName = "Test", platform = "test" };

        Assert.Equal((HttpStatusCode.BadRequest, ProblemCodes.BadRequest, "Benutzername oder Passwort fehlt. Gib beides ein und versuch es noch einmal."),
            Short(await host.SendAsync(HttpMethod.Post, "/api/v1/auth/login", "de", body: missing)));
        Assert.Equal((HttpStatusCode.BadRequest, ProblemCodes.BadRequest, "The user name or password is missing. Enter both and try again."),
            Short(await host.SendAsync(HttpMethod.Post, "/api/v1/auth/login", "en", body: missing)));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task The_own_password_change_follows_the_user_locale_over_the_header(DatabaseKind kind)
    {
        await using var host = await AuthHost.StartAsync(kind, postgres, Ct);
        var alice = await host.CreateUserAsync("alice", Password, UserRole.User, Ct);
        var token = (await host.LoginAsync("alice", Password, Ct)).AccessToken;
        const string Path = "/api/v1/users/me/password";
        var tooShort = new { currentPassword = Password, newPassword = "short" };
        var wrongCurrent = new { currentPassword = "wrong password", newPassword = "a long new password" };

        await host.SetLocaleAsync(alice.Id, "de");
        Assert.Equal((HttpStatusCode.BadRequest, ProblemCodes.PasswordInvalid, "Das Passwort braucht 8 bis 1024 Zeichen. Wähl ein anderes Passwort."),
            Short(await host.SendAsync(HttpMethod.Put, Path, "en", token, tooShort)));
        Assert.Equal((HttpStatusCode.Forbidden, ProblemCodes.InvalidCredentials, "Das aktuelle Passwort stimmt nicht. Prüf es und versuch es noch einmal."),
            Short(await host.SendAsync(HttpMethod.Put, Path, "en", token, wrongCurrent)));
        Assert.Equal((HttpStatusCode.NotFound, ProblemCodes.DeviceNotFound, "Dieses Gerät gibt es nicht. Lade die Seite neu."),
            Short(await host.SendAsync(HttpMethod.Delete, $"{ApiKeyApi.OwnDevicesPath}/{Guid.CreateVersion7()}", "en", token)));

        await host.SetLocaleAsync(alice.Id, "en");
        Assert.Equal((HttpStatusCode.BadRequest, ProblemCodes.PasswordInvalid, "The password needs 8 to 1024 characters. Choose a different password."),
            Short(await host.SendAsync(HttpMethod.Put, Path, "de", token, tooShort)));
        Assert.Equal((HttpStatusCode.Forbidden, ProblemCodes.InvalidCredentials, "The current password is wrong. Check it and try again."),
            Short(await host.SendAsync(HttpMethod.Put, Path, "de", token, wrongCurrent)));
        Assert.Equal((HttpStatusCode.NotFound, ProblemCodes.DeviceNotFound, "This device does not exist. Reload the page."),
            Short(await host.SendAsync(HttpMethod.Delete, $"{ApiKeyApi.OwnDevicesPath}/{Guid.CreateVersion7()}", "de", token)));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task The_admin_device_list_names_its_page_size_limit_in_the_admin_locale(DatabaseKind kind)
    {
        await using var host = await AuthHost.StartAsync(kind, postgres, Ct);
        var root = await host.CreateUserAsync("root", Password, UserRole.Admin, Ct);
        var token = (await host.LoginAsync("root", Password, Ct)).AccessToken;

        await host.SetLocaleAsync(root.Id, "de");
        Assert.Equal((HttpStatusCode.BadRequest, ProblemCodes.BadRequest,
                "Die Seitenposition ist ungültig oder die Seitengröße liegt nicht zwischen 1 und 200. Lade die Liste neu."),
            Short(await host.SendAsync(HttpMethod.Get, "/api/v1/devices?limit=0", "en", token)));
        await host.SetLocaleAsync(root.Id, null);
        Assert.Equal((HttpStatusCode.BadRequest, ProblemCodes.BadRequest,
                "The page position is invalid or the page size is not between 1 and 200. Reload the list."),
            Short(await host.SendAsync(HttpMethod.Get, "/api/v1/devices?limit=0", "en", token)));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Rejected_tokens_and_api_keys_carry_their_site_text_in_the_header_language(DatabaseKind kind)
    {
        await using var host = await AuthHost.StartAsync(kind, postgres, Ct);
        var alice = await host.CreateUserAsync("alice", Password, UserRole.User, Ct);
        await host.SetLocaleAsync(alice.Id, "de");
        var tokens = await host.LoginAsync("alice", Password, Ct);
        var other = await host.LoginAsync("alice", Password, Ct);
        var revoked = other.AccessToken;
        var key = await ApiKeyApi.CreateAsync(host, tokens.AccessToken);
        Assert.Equal(HttpStatusCode.NoContent, (await host.SendAsync(HttpMethod.Delete, $"{ApiKeyApi.KeysPath}/{key.Id}", "en", tokens.AccessToken)).Status);
        Assert.Equal(HttpStatusCode.NoContent,
            (await host.SendAsync(HttpMethod.Delete, $"{ApiKeyApi.OwnDevicesPath}/{other.DeviceId}", "en", tokens.AccessToken)).Status);

        Assert.Equal((HttpStatusCode.Unauthorized, ProblemCodes.ApiKeyInvalid,
                "Dieser API-Schlüssel wurde gelöscht oder gilt nicht mehr. Leg in deinem Konto einen neuen API-Schlüssel an."),
            Short(await host.SendAsync(HttpMethod.Get, "/api/v1/users/me", "de", key.Key)));
        Assert.Equal((HttpStatusCode.Unauthorized, ProblemCodes.ApiKeyInvalid,
                "This API key was deleted or is no longer valid. Create a new API key in your account."),
            Short(await host.SendAsync(HttpMethod.Get, "/api/v1/users/me", "en", key.Key)));
        Assert.Equal((HttpStatusCode.Unauthorized, ProblemCodes.TokenRevoked,
                "Deine Anmeldung gilt nicht mehr. Die App versucht, sie zu erneuern, sonst melde dich neu an."),
            Short(await host.SendAsync(HttpMethod.Get, "/api/v1/users/me", "de", revoked)));
        Assert.Equal((HttpStatusCode.Unauthorized, ProblemCodes.TokenRevoked,
                "Your sign-in is no longer valid. The app tries to renew it, otherwise sign in again."),
            Short(await host.SendAsync(HttpMethod.Get, "/api/v1/users/me", "en", revoked)));

        host.Clock.Advance(AccessTokenService.Lifetime);
        Assert.Equal((HttpStatusCode.Unauthorized, ProblemCodes.TokenExpired, "Deine Anmeldung ist abgelaufen. Die App erneuert sie, sonst melde dich neu an."),
            Short(await host.SendAsync(HttpMethod.Get, "/api/v1/users/me", "de", tokens.AccessToken)));
        Assert.Equal((HttpStatusCode.Unauthorized, ProblemCodes.TokenExpired, "Your sign-in has expired. The app renews it, otherwise sign in again."),
            Short(await host.SendAsync(HttpMethod.Get, "/api/v1/users/me", "en", tokens.AccessToken)));
    }
}
