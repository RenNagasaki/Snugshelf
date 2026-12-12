using System.Net;
using System.Security.Cryptography;
using System.Text;
using Microsoft.EntityFrameworkCore;
using Snugshelf.Core.Data;
using Snugshelf.Core.Entities;
using Snugshelf.Integrations.YouTube;
using Snugshelf.IntegrationTests.Database;
using Snugshelf.IntegrationTests.Metadata;
using Snugshelf.IntegrationTests.Postgres;
using Snugshelf.Server.Api;
using Snugshelf.Server.Tests;
using static Snugshelf.IntegrationTests.YouTube.YouTubeHosts;

namespace Snugshelf.IntegrationTests.YouTube;

/// <summary>
/// The admin settings (write-only secret and key), the one-time OAuth subscription import and the CSP sources that follow
/// the existence of a YouTube library (D155 (i)). Both providers.
/// </summary>
public sealed class YouTubeSettingsAndOAuthTests(PostgresFixture postgres)
{
    private const string Secret = "GOCSPX-test-secret-value";
    private const string Key = "AIzaSyTestKey000000000000000000000000000";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static async Task<YouTubeSettingsResponse> PutSettingsAsync(ItemHost host, object body) =>
        await host.ReadAsync<YouTubeSettingsResponse>(await host.SendAsync(HttpMethod.Put, "/youtube/settings", body));

    private static Dictionary<string, string> Query(string url) =>
        new Uri(url).Query.TrimStart('?').Split('&').Select(p => p.Split('=', 2))
            .ToDictionary(p => p[0], p => Uri.UnescapeDataString(p[1]), StringComparer.Ordinal);

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task The_settings_write_keeps_secret_and_key_write_only_and_touches_only_their_columns(DatabaseKind kind)
    {
        await using var host = await StartAsync(kind, postgres, new FakeYouTube());
        long version;
        await using (var db = await host.ContextAsync())
            version = await db.ServerSettings.Select(s => s.Version).SingleAsync(Ct);

        var stored = await PutSettingsAsync(host, new { clientId = "client-1.apps.example", clientSecret = Secret, apiKey = Key });
        var kept = await PutSettingsAsync(host, new { clientId = "client-2.apps.example" });
        var removed = await PutSettingsAsync(host, new { apiKey = "" });
        var invalid = await host.SendAsync(HttpMethod.Put, "/youtube/settings", new { clientSecret = "has space" });
        var asUser = await host.SendAsync(HttpMethod.Get, "/youtube/settings", userId: await host.AddUserAsync());
        var serverSettings = await (await host.SendAsync(HttpMethod.Get, "/server-settings")).Content.ReadAsStringAsync(Ct);
        var raw = await (await host.SendAsync(HttpMethod.Get, "/youtube/settings")).Content.ReadAsStringAsync(Ct);

        Assert.Equal(("client-1.apps.example", true, true), (stored.ClientId, stored.HasSecret, stored.HasApiKey));
        Assert.Equal(("client-2.apps.example", true, true), (kept.ClientId, kept.HasSecret, kept.HasApiKey));
        Assert.Equal(("client-2.apps.example", true, false), (removed.ClientId, removed.HasSecret, removed.HasApiKey));
        Assert.Equal("http://localhost/api/v1/youtube/oauth/callback", removed.RedirectUri);
        Assert.Equal((HttpStatusCode.BadRequest, YouTubeErrors.SettingsInvalid), (invalid.StatusCode, await ItemHost.CodeAsync(invalid)));
        Assert.Equal(HttpStatusCode.Forbidden, asUser.StatusCode);
        Assert.DoesNotContain(Secret, raw, StringComparison.Ordinal);
        Assert.DoesNotContain("client-2", serverSettings, StringComparison.Ordinal);
        Assert.DoesNotContain("youTube", serverSettings, StringComparison.OrdinalIgnoreCase);
        await using var check = await host.ContextAsync();
        var row = await check.ServerSettings.AsNoTracking().SingleAsync(Ct);
        Assert.NotNull(row.YouTubeOAuthClientSecretEncrypted);
        Assert.DoesNotContain(Secret, row.YouTubeOAuthClientSecretEncrypted, StringComparison.Ordinal);
        Assert.Null(row.YouTubeApiKeyEncrypted);
        Assert.Equal(version, row.Version);
        Assert.DoesNotContain(host.Host.Logs.RenderedWithProperties(), line => line.Contains(Secret, StringComparison.Ordinal) || line.Contains(Key, StringComparison.Ordinal));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task The_import_runs_once_for_its_user_with_pkce_and_keeps_no_token(DatabaseKind kind)
    {
        var fake = new FakeYouTube { Subscriptions = [(ChannelA, "Werkstatt"), (ChannelB, "Garten")] };
        await using var host = await StartAsync(kind, postgres, fake);
        var library = await CreateLibraryAsync(host);
        var user = await UserAsync(host, library.Id);
        var other = await UserAsync(host, library.Id);

        var unconfigured = await host.SendAsync(HttpMethod.Get, $"/youtube/oauth/start?libraryId={library.Id}", userId: user);
        Assert.Equal((HttpStatusCode.Conflict, YouTubeErrors.OAuthNotConfigured), (unconfigured.StatusCode, await ItemHost.CodeAsync(unconfigured)));
        await PutSettingsAsync(host, new { clientId = "client-1.apps.example", clientSecret = Secret });

        var start = await host.ReadAsync<YouTubeOAuthStartResponse>(await host.SendAsync(HttpMethod.Get, $"/youtube/oauth/start?libraryId={library.Id}", userId: user));
        var query = Query(start.Url);
        Assert.StartsWith(YouTubeApi.AuthorizeUrl + "?", start.Url, StringComparison.Ordinal);
        Assert.Equal(("client-1.apps.example", "code", YouTubeApi.ReadOnlyScope, "S256", "http://localhost/api/v1/youtube/oauth/callback"),
            (query["client_id"], query["response_type"], query["scope"], query["code_challenge_method"], query["redirect_uri"]));

        var wrongState = await host.Client.GetAsync($"/api/v1/youtube/oauth/callback?state=forged&code=abc", Ct);
        Assert.Equal((HttpStatusCode.BadRequest, YouTubeErrors.OAuthStateInvalid), (wrongState.StatusCode, await ItemHost.CodeAsync(wrongState)));

        var callback = await host.Client.GetAsync($"/api/v1/youtube/oauth/callback?state={Uri.EscapeDataString(query["state"])}&code=auth-code-1", Ct);
        Assert.Equal(HttpStatusCode.Redirect, callback.StatusCode);
        var location = callback.Headers.Location!.ToString();
        Assert.StartsWith($"/youtube/{library.Id:D}?import=", location, StringComparison.Ordinal);
        var importId = Uri.UnescapeDataString(location[(location.IndexOf("import=", StringComparison.Ordinal) + "import=".Length)..]);

        var exchange = Assert.Single(fake.Calls, c => c.Url == YouTubeApi.TokenUrl);
        var form = exchange.Body!.Split('&').Select(p => p.Split('=', 2)).ToDictionary(p => p[0], p => Uri.UnescapeDataString(p[1]), StringComparer.Ordinal);
        Assert.Equal(("auth-code-1", "client-1.apps.example", Secret, "http://localhost/api/v1/youtube/oauth/callback"),
            (form["code"], form["client_id"], form["client_secret"], form["redirect_uri"]));
        var challenge = Convert.ToBase64String(SHA256.HashData(Encoding.ASCII.GetBytes(form["code_verifier"]))).TrimEnd('=').Replace('+', '-').Replace('/', '_');
        Assert.Equal(query["code_challenge"], challenge);

        var replay = await host.Client.GetAsync($"/api/v1/youtube/oauth/callback?state={Uri.EscapeDataString(query["state"])}&code=auth-code-1", Ct);
        var foreign = await host.SendAsync(HttpMethod.Get, $"/youtube/oauth/import/{importId}", userId: other);
        var unknown = await host.SendAsync(HttpMethod.Get, "/youtube/oauth/import/unknown-id", userId: user);
        var list = await host.ReadAsync<YouTubeImportView>(await host.SendAsync(HttpMethod.Get, $"/youtube/oauth/import/{importId}", userId: user));
        var second = await host.SendAsync(HttpMethod.Get, $"/youtube/oauth/import/{importId}", userId: user);

        Assert.Equal(HttpStatusCode.BadRequest, replay.StatusCode);
        Assert.Equal((HttpStatusCode.NotFound, YouTubeErrors.ImportNotFound), (foreign.StatusCode, await ItemHost.CodeAsync(foreign)));
        Assert.Equal(HttpStatusCode.NotFound, unknown.StatusCode);
        Assert.Equal(library.Id, list.LibraryId);
        Assert.Equal([new YouTubeChannelInfo(ChannelA, "Werkstatt"), new YouTubeChannelInfo(ChannelB, "Garten")], list.Channels);
        Assert.Equal(HttpStatusCode.NotFound, second.StatusCode);
        // The token only travels to the subscription call: never into a log line, the database or an answer.
        Assert.Equal("Bearer " + fake.AccessToken, Assert.Single(fake.Calls, c => c.Url.Contains("subscriptions", StringComparison.Ordinal)).Headers["Authorization"]);
        Assert.DoesNotContain(host.Host.Logs.RenderedWithProperties(),
            line => line.Contains(fake.AccessToken, StringComparison.Ordinal) || line.Contains("auth-code-1", StringComparison.Ordinal));
        await using var db = await host.ContextAsync();
        var settings = await db.ServerSettings.AsNoTracking().SingleAsync(Ct);
        Assert.DoesNotContain(fake.AccessToken, $"{settings.YouTubeOAuthClientId}{settings.YouTubeOAuthClientSecretEncrypted}{settings.YouTubeApiKeyEncrypted}", StringComparison.Ordinal);
        Assert.Equal(0, await db.YouTubeFollows.CountAsync(Ct));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task A_denied_sign_in_redirects_with_the_error_and_the_start_needs_the_library(DatabaseKind kind)
    {
        var fake = new FakeYouTube();
        await using var host = await StartAsync(kind, postgres, fake);
        var library = await CreateLibraryAsync(host);
        var other = await CreateLibraryAsync(host, "Other");
        var user = await UserAsync(host, library.Id);
        await PutSettingsAsync(host, new { clientId = "client-1.apps.example", clientSecret = Secret });

        var foreign = await host.SendAsync(HttpMethod.Get, $"/youtube/oauth/start?libraryId={other.Id}", userId: user);
        var start = await host.ReadAsync<YouTubeOAuthStartResponse>(await host.SendAsync(HttpMethod.Get, $"/youtube/oauth/start?libraryId={library.Id}", userId: user));
        var denied = await host.Client.GetAsync($"/api/v1/youtube/oauth/callback?error=access_denied&state={Uri.EscapeDataString(Query(start.Url)["state"])}", Ct);

        Assert.Equal((HttpStatusCode.NotFound, YouTubeErrors.LibraryNotFound), (foreign.StatusCode, await ItemHost.CodeAsync(foreign)));
        Assert.Equal(HttpStatusCode.Redirect, denied.StatusCode);
        Assert.Equal($"/youtube/{library.Id:D}?importError={YouTubeErrors.OAuthDenied}", denied.Headers.Location!.ToString());
        Assert.DoesNotContain(fake.Calls, c => c.Url == YouTubeApi.TokenUrl);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task The_csp_has_the_youtube_sources_only_while_a_youtube_library_exists(DatabaseKind kind)
    {
        await using var host = await StartAsync(kind, postgres, new FakeYouTube());
        await host.SendAsync(HttpMethod.Put, "/server-settings", new { metadataLanguage = "en-US", trailerEmbedEnabled = false });

        var before = await CspAsync(host);
        var library = await CreateLibraryAsync(host);
        var with = await CspAsync(host);
        var deleted = await host.SendAsync(HttpMethod.Delete, $"/libraries/{library.Id}");
        Assert.Equal(HttpStatusCode.Accepted, deleted.StatusCode);
        var after = await CspAsync(host);

        Assert.DoesNotContain("i.ytimg.com", before, StringComparison.Ordinal);
        Assert.DoesNotContain("frame-src", before, StringComparison.Ordinal);
        Assert.Contains("img-src 'self' data: blob: https://i.ytimg.com;", with, StringComparison.Ordinal);
        Assert.EndsWith("frame-src https://www.youtube-nocookie.com", with, StringComparison.Ordinal);
        Assert.DoesNotContain("i.ytimg.com", after, StringComparison.Ordinal);
    }

    private static async Task<string> CspAsync(ItemHost host)
    {
        var response = await host.Client.GetAsync("/api/v1/system/info", Ct);
        return response.Headers.GetValues("Content-Security-Policy").Single();
    }
}
