using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Snugshelf.Core.Data;
using Snugshelf.IntegrationTests.Database;
using Snugshelf.IntegrationTests.Postgres;
using Snugshelf.Server.Appearance;
using Snugshelf.Server.Http;
using Snugshelf.Server.Settings;
using Snugshelf.Server.Startup;
using Snugshelf.Server.Tests;

namespace Snugshelf.IntegrationTests.Appearance;

/// <summary>
/// Erscheinungsbild des Servers (D116) auf beiden Providern: Standard aus der Migration, Ersetzen, Prüfung, Rechte. Dazu
/// the CSP that follows the trailer setting (<c>frame-src</c> for the YouTube player).
/// </summary>
public sealed class AppearanceTests(PostgresFixture postgres)
{
    private const string Path = "/api/v1/appearance";
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private sealed class Running(TestDatabase db, TestHost host) : IAsyncDisposable
    {
        public HttpClient Client { get; } = host.CreateClient();

        public IServiceProvider Services => host.Services;

        public Task<HttpResponseMessage> SendAsync(HttpMethod method, AuthenticationHeaderValue? auth, object? body = null) =>
            SendToAsync(method, Path, auth, body);

        public async Task<HttpResponseMessage> SendToAsync(HttpMethod method, string path, AuthenticationHeaderValue? auth, object? body = null)
        {
            using var request = new HttpRequestMessage(method, path);
            request.Headers.Authorization = auth;
            if (body is not null)
                request.Content = JsonContent.Create(body, options: Json);
            return await Client.SendAsync(request, Ct);
        }

        public async Task<AppearanceView> ReadAsync()
        {
            using var response = await SendAsync(HttpMethod.Get, auth: null);
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            return (await response.Content.ReadFromJsonAsync<AppearanceView>(Json, Ct))!;
        }

        public async ValueTask DisposeAsync()
        {
            Client.Dispose();
            await host.DisposeAsync();
            db.Dispose();
        }
    }

    private async Task<Running> StartAsync(DatabaseKind kind)
    {
        var db = await TestDatabase.CreateAsync(kind, postgres, Ct);
        var host = await db.StartHostWithTestAuthAsync(Ct);
        Assert.True(host.ExitCode == ExitCodes.Ok, host.Messages);
        return new Running(db, host);
    }

    private static readonly AuthenticationHeaderValue Admin = TestAuth.Admin(Guid.CreateVersion7());

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Fresh_database_serves_the_default_without_sign_in(DatabaseKind kind)
    {
        await using var running = await StartAsync(kind);

        var view = await running.ReadAsync();

        Assert.Equal(new AppearanceView("lilac", "dark", "round", "expressive", null, true, null), view);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Admin_replaces_the_appearance_for_everyone(DatabaseKind kind)
    {
        await using var running = await StartAsync(kind);

        using var response = await running.SendAsync(HttpMethod.Put, Admin,
            new AppearanceUpdate("coral", "light", "square", "neutral", "  Kino im Keller  ", false));

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var read = await running.ReadAsync();
        Assert.Equal(("coral", "light", "square", "neutral", "Kino im Keller", false),
            (read.Accent, read.Mode, read.Corners, read.Headings, read.ServerName, read.HomeHero));
        Assert.NotNull(read.UpdatedAt);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Blank_server_name_falls_back_to_the_product_name(DatabaseKind kind)
    {
        await using var running = await StartAsync(kind);
        using var named = await running.SendAsync(HttpMethod.Put, Admin, new AppearanceUpdate("mint", "dark", "soft", "expressive", "Daheim", true));

        using var cleared = await running.SendAsync(HttpMethod.Put, Admin, new AppearanceUpdate("mint", "dark", "soft", "expressive", "   ", true));

        Assert.Equal(HttpStatusCode.OK, cleared.StatusCode);
        Assert.Null((await running.ReadAsync()).ServerName);
    }

    public static TheoryData<DatabaseKind, string, string, string, string, string?> InvalidUpdates()
    {
        var data = new TheoryData<DatabaseKind, string, string, string, string, string?>();
        foreach (var kind in new[] { DatabaseKind.Postgres, DatabaseKind.Sqlite })
        {
            data.Add(kind, "#ff0000", "dark", "round", "expressive", null);
            data.Add(kind, "lilac", "sepia", "round", "expressive", null);
            data.Add(kind, "lilac", "dark", "pointy", "expressive", null);
            data.Add(kind, "lilac", "dark", "round", "comic", null);
            data.Add(kind, "Lilac", "dark", "round", "expressive", null);
            data.Add(kind, "lilac", "dark", "round", "expressive", new string('x', 61));
        }
        return data;
    }

    [Theory]
    [MemberData(nameof(InvalidUpdates))]
    public async Task Unknown_key_or_long_name_is_rejected_and_nothing_changes(DatabaseKind kind, string accent, string mode, string corners,
        string headings, string? name)
    {
        await using var running = await StartAsync(kind);

        using var response = await running.SendAsync(HttpMethod.Put, Admin, new AppearanceUpdate(accent, mode, corners, headings, name, false));

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Contains("\"request.invalid\"", await response.Content.ReadAsStringAsync(Ct), StringComparison.Ordinal);
        Assert.Equal(new AppearanceView("lilac", "dark", "round", "expressive", null, true, null), await running.ReadAsync());
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Server_name_of_exactly_sixty_characters_is_accepted(DatabaseKind kind)
    {
        await using var running = await StartAsync(kind);
        var name = new string('x', 60);

        using var response = await running.SendAsync(HttpMethod.Put, Admin, new AppearanceUpdate("sky", "dark", "round", "expressive", name, true));

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(name, (await running.ReadAsync()).ServerName);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Only_admins_may_replace(DatabaseKind kind)
    {
        await using var running = await StartAsync(kind);
        var update = new AppearanceUpdate("honey", "light", "soft", "neutral", "Fremd", false);

        using var user = await running.SendAsync(HttpMethod.Put, TestAuth.User(Guid.CreateVersion7()), update);
        using var anonymous = await running.SendAsync(HttpMethod.Put, auth: null, update);

        Assert.Equal(HttpStatusCode.Forbidden, user.StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, anonymous.StatusCode);
        Assert.Equal("lilac", (await running.ReadAsync()).Accent);
    }

    private const string WebUi = "/";
    private const string Presentation = "/api/v1/playback/presentation";

    private static async Task<string> CspAsync(Running running, string path, AuthenticationHeaderValue? auth = null)
    {
        using var response = await running.SendToAsync(HttpMethod.Get, path, auth);
        return response.Headers.GetValues("Content-Security-Policy").Single();
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Trailer_setting_decides_the_youtube_frame_source_of_every_response(DatabaseKind kind)
    {
        await using var running = await StartAsync(kind);
        var user = TestAuth.User(Guid.CreateVersion7());

        Assert.Equal(SnugshelfSecurity.ContentSecurityPolicyWithTrailers, await CspAsync(running, WebUi));
        Assert.Equal(SnugshelfSecurity.ContentSecurityPolicyWithTrailers, await CspAsync(running, Path));
        Assert.True((await ReadPresentationAsync(running, user)).TrailerEmbedEnabled);

        using var off = await running.SendToAsync(HttpMethod.Put, "/api/v1/server-settings", Admin, new { metadataLanguage = "en-US", trailerEmbedEnabled = false });

        Assert.Equal(HttpStatusCode.OK, off.StatusCode);
        Assert.False((await off.Content.ReadFromJsonAsync<ServerSettingsView>(Json, Ct))!.TrailerEmbedEnabled);
        Assert.Equal(SnugshelfSecurity.ContentSecurityPolicy, await CspAsync(running, WebUi));
        Assert.Equal(SnugshelfSecurity.ContentSecurityPolicy, await CspAsync(running, Path));
        Assert.Equal(SnugshelfSecurity.ContentSecurityPolicy, await CspAsync(running, Presentation, user));
        Assert.Equal(new PresentationSettings(true, true, 50, false), await ReadPresentationAsync(running, user));

        using var on = await running.SendToAsync(HttpMethod.Put, "/api/v1/server-settings", Admin, new { metadataLanguage = "en-US", trailerEmbedEnabled = true });

        Assert.Equal(HttpStatusCode.OK, on.StatusCode);
        Assert.Equal(SnugshelfSecurity.ContentSecurityPolicyWithTrailers, await CspAsync(running, WebUi));
    }

    /// <summary>A failed read (database not migrated yet) answers the default without caching it, the next read sees the stored value.</summary>
    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Snapshot_reads_the_stored_value_again_after_a_failed_read(DatabaseKind kind)
    {
        await using var running = await StartAsync(kind);
        using var off = await running.SendToAsync(HttpMethod.Put, "/api/v1/server-settings", Admin, new { metadataLanguage = "en-US", trailerEmbedEnabled = false });
        Assert.Equal(HttpStatusCode.OK, off.StatusCode);
        var snapshot = new ServerSettingsSnapshot(new FailingOnce(running.Services));

        Assert.True(await snapshot.TrailerEmbedEnabledAsync(Ct));
        Assert.False(await snapshot.TrailerEmbedEnabledAsync(Ct));
    }

    private static async Task<PresentationSettings> ReadPresentationAsync(Running running, AuthenticationHeaderValue user)
    {
        using var response = await running.SendToAsync(HttpMethod.Get, Presentation, user);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<PresentationSettings>(Json, Ct))!;
    }

    private sealed class FailingOnce(IServiceProvider inner) : IServiceProvider
    {
        private int _calls;

        public object? GetService(Type serviceType) =>
            Interlocked.Increment(ref _calls) == 1 ? throw new InvalidOperationException("database not migrated") : inner.GetService(serviceType);
    }
}
