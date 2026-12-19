using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Snugshelf.Core.Data;
using Snugshelf.Core.Entities;
using Snugshelf.Data;
using Snugshelf.IntegrationTests.Auth;
using Snugshelf.IntegrationTests.Database;
using Snugshelf.IntegrationTests.Metadata;
using Snugshelf.IntegrationTests.Playback;
using Snugshelf.IntegrationTests.Postgres;
using Snugshelf.Server.Auth;
using Snugshelf.Server.Tests;
using Snugshelf.Server.Users;

namespace Snugshelf.IntegrationTests.Users;

/// <summary>
/// User language (D162): <c>language</c> and <c>effectiveLanguage</c> in <c>/users/me</c>, <c>PUT /users/me/language</c>, the
/// event <c>user-language</c>, the export and the forced-subtitle fallback of <c>decide</c>. Both providers.
/// </summary>
public sealed class UserLanguageTests(PostgresFixture postgres)
{
    private const string Path = "/users/me/language";
    private const string Password = "correct horse";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static async Task<UserView> MeAsync(ItemHost host, Guid? user = null) =>
        await host.ReadAsync<UserView>(await host.SendAsync(HttpMethod.Get, "/users/me", userId: user));

    private static async Task<UserLanguageView> PutAsync(ItemHost host, string? language, Guid? user = null) =>
        await host.ReadAsync<UserLanguageView>(await host.SendAsync(HttpMethod.Put, Path, new { language }, user));

    private static async Task SetServerLanguageAsync(SnugshelfDbContext db, string language) =>
        await db.ServerSettings.Where(s => s.Id == ServerSettings.SingletonId).ExecuteUpdateAsync(s => s.SetProperty(x => x.MetadataLanguage, language), Ct);

    private static async Task<string?> StoredAsync(ItemHost host, Guid user)
    {
        await using var db = await host.ContextAsync();
        return await db.Users.AsNoTracking().Where(u => u.Id == user).Select(u => u.Locale).SingleAsync(Ct);
    }

    private static async Task<SseReader> EventsAsync(ItemHost host, Guid user)
    {
        var request = new HttpRequestMessage(HttpMethod.Get, "/api/v1/events");
        request.Headers.Authorization = TestAuth.User(user);
        var response = await host.Client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, Ct);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var reader = new SseReader(await response.Content.ReadAsStreamAsync(Ct));
        Assert.Equal("connected", (await reader.ReadAsync(Ct)).Comment);
        return reader;
    }

    private static async Task<(string? Language, string Effective)> NextLanguageEventAsync(SseReader reader)
    {
        var item = await reader.ReadEventAsync(Ct);
        Assert.Equal("user-language", item.Event);
        var data = JsonDocument.Parse(item.Data!).RootElement;
        var language = data.GetProperty("language");
        return (language.ValueKind == JsonValueKind.Null ? null : language.GetString(), data.GetProperty("effectiveLanguage").GetString()!);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task An_unset_user_follows_the_base_of_the_server_language_on_every_read(DatabaseKind kind)
    {
        await using var host = await ItemHost.StartAsync(kind, postgres);
        var unset = await host.AddUserAsync();
        var english = await host.AddUserAsync();
        await PutAsync(host, "en", english);

        foreach (var (server, expected) in new[] { ("de-DE", "de"), ("de", "de"), ("fr-FR", "en"), ("en-US", "en"), ("ja", "en") })
        {
            await using (var db = await host.ContextAsync())
                await SetServerLanguageAsync(db, server);
            var me = await MeAsync(host, unset);
            Assert.Equal((null, expected), (me.Language, me.EffectiveLanguage));
            var other = await MeAsync(host, english);
            Assert.Equal(("en", "en"), (other.Language, other.EffectiveLanguage));
        }
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Language_is_stored_reset_and_returned(DatabaseKind kind)
    {
        await using var host = await ItemHost.StartAsync(kind, postgres);
        await using (var db = await host.ContextAsync())
            await SetServerLanguageAsync(db, "en-US");
        var user = await host.AddUserAsync();

        Assert.Equal(new UserLanguageView("de", "de"), await PutAsync(host, "de", user));
        Assert.Equal("de", await StoredAsync(host, user));
        var me = await MeAsync(host, user);
        Assert.Equal(("de", "de"), (me.Language, me.EffectiveLanguage));

        Assert.Equal(new UserLanguageView("en", "en"), await PutAsync(host, "en", user));
        Assert.Equal("en", await StoredAsync(host, user));

        await using (var db = await host.ContextAsync())
            await SetServerLanguageAsync(db, "de-AT");
        Assert.Equal(new UserLanguageView(null, "de"), await PutAsync(host, null, user));
        Assert.Null(await StoredAsync(host, user));
        me = await MeAsync(host, user);
        Assert.Equal((null, "de"), (me.Language, me.EffectiveLanguage));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Other_values_and_a_missing_body_are_400_and_keep_the_stored_language(DatabaseKind kind)
    {
        await using var host = await ItemHost.StartAsync(kind, postgres);
        var user = await host.AddUserAsync();
        await PutAsync(host, "de", user);

        foreach (var invalid in new[] { "fr", "DE", "de-DE", "", " de", "ger" })
        {
            using var response = await host.SendAsync(HttpMethod.Put, Path, new { language = invalid }, user);
            Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
            Assert.Equal("request.invalid", await ItemHost.CodeAsync(response));
        }
        var request = new HttpRequestMessage(HttpMethod.Put, "/api/v1" + Path);
        request.Headers.Authorization = TestAuth.User(user);
        request.Content = new StringContent("", MediaTypeHeaderValue.Parse("application/json"));
        using (var empty = await host.Client.SendAsync(request, Ct))
        {
            Assert.Equal(HttpStatusCode.BadRequest, empty.StatusCode);
            Assert.Equal("request.invalid", await ItemHost.CodeAsync(empty));
        }

        Assert.Equal("de", await StoredAsync(host, user));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task The_event_reaches_only_the_own_user(DatabaseKind kind)
    {
        await using var host = await ItemHost.StartAsync(kind, postgres);
        await using (var db = await host.ContextAsync())
            await SetServerLanguageAsync(db, "de-DE");
        var a = await host.AddUserAsync();
        var b = await host.AddUserAsync();
        var admin = await host.AddUserAsync(UserRole.Admin);
        using var aEvents = await EventsAsync(host, a);
        using var bEvents = await EventsAsync(host, b);
        using var adminEvents = await EventsAsync(host, admin);

        await PutAsync(host, "en", a);
        Assert.Equal(("en", "en"), await NextLanguageEventAsync(aEvents));

        await PutAsync(host, null, b);
        await PutAsync(host, "en", admin);
        Assert.Equal(((string?)null, "de"), await NextLanguageEventAsync(bEvents));
        Assert.Equal(("en", "en"), await NextLanguageEventAsync(adminEvents));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task The_admin_lists_carry_no_language(DatabaseKind kind)
    {
        await using var host = await ItemHost.StartAsync(kind, postgres);
        var user = await host.AddUserAsync();
        await PutAsync(host, "de", user);

        var single = await host.ReadAsync<UserView>(await host.SendAsync(HttpMethod.Get, $"/users/{user}"));
        Assert.Equal((null, null), (single.Language, single.EffectiveLanguage));
        var list = await host.ReadAsync<List<UserView>>(await host.SendAsync(HttpMethod.Get, "/users"));
        Assert.Contains(list, u => u.Id == user);
        Assert.All(list, u => Assert.Equal((null, null), (u.Language, u.EffectiveLanguage)));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task An_invited_user_starts_unset_and_the_export_carries_the_stored_value(DatabaseKind kind)
    {
        await using var host = await AuthHost.StartAsync(kind, postgres, Ct);
        await host.CreateUserAsync("root", Password, UserRole.Admin, Ct);
        var root = await host.LoginAsync("root", Password, Ct);
        InvitationCreated invitation;
        using (var invite = await host.SendJsonAsync(HttpMethod.Post, "/api/v1/users/invite", root.AccessToken, new { role = "user" }, Ct))
            invitation = (await invite.Content.ReadFromJsonAsync<InvitationCreated>(AuthHost.Json, Ct))!;
        using (var accept = await host.Client.PostAsJsonAsync("/api/v1/auth/invite", new { code = invitation.Code, username = "carol", password = Password }, Ct))
            Assert.Equal(HttpStatusCode.Created, accept.StatusCode);
        var carol = await host.LoginAsync("carol", Password, Ct);

        using (var me = await host.SendAsync(HttpMethod.Get, "/api/v1/users/me", carol.AccessToken, Ct))
        {
            var view = (await me.Content.ReadFromJsonAsync<UserView>(AuthHost.Json, Ct))!;
            Assert.Equal((null, "en"), (view.Language, view.EffectiveLanguage));
        }
        Assert.Equal(JsonValueKind.Null, (await ExportedLocaleAsync(host, carol)).ValueKind);

        using (var put = await host.SendJsonAsync(HttpMethod.Put, "/api/v1" + Path, carol.AccessToken, new { language = "de" }, Ct))
            Assert.Equal(HttpStatusCode.OK, put.StatusCode);
        Assert.Equal("de", (await ExportedLocaleAsync(host, carol)).GetString());
    }

    private static async Task<JsonElement> ExportedLocaleAsync(AuthHost host, AuthTokens tokens)
    {
        using var response = await host.SendAsync(HttpMethod.Get, "/api/v1/users/me/export", tokens.AccessToken, Ct);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return JsonDocument.Parse(await response.Content.ReadAsStringAsync(Ct)).RootElement.GetProperty("user").GetProperty("locale").Clone();
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Decide_without_ui_language_picks_forced_subtitles_by_the_effective_language(DatabaseKind kind)
    {
        var (host, admin) = await PlaybackHarness.StartAsync(kind, postgres, Ct);
        await using var _ = host;
        var media = await PlaybackHarness.AddMovieAsync(host, admin, Ct);
        var forced = new MediaStream { MediaFileId = media.FileId, Index = 3, Type = MediaStreamType.Subtitle, Codec = "subrip", Language = "ger", IsForced = true };
        await using (var db = await host.DbAsync(Ct))
        {
            db.MediaStreams.Add(forced);
            await db.SaveChangesAsync(Ct);
        }

        async Task<Guid?> SubtitleAsync(string server, object? uiLanguage = null)
        {
            await using (var db = await host.DbAsync(Ct))
                await SetServerLanguageAsync(db, server);
            using var response = await PlaybackHarness.SendDecideAsync(host, admin,
                new { itemId = media.ItemId, uiLanguage, deviceProfile = Profiles.Mkv }, Ct);
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            return (await response.Content.ReadFromJsonAsync<Core.Playback.DecideResponse>(PlaybackHarness.Json, Ct))!.SubtitleStreamId;
        }

        Assert.Equal(forced.Id, await SubtitleAsync("de-DE"));
        Assert.Null(await SubtitleAsync("en-US"));
        Assert.Null(await SubtitleAsync("de-DE", "en"));

        using (var put = await host.SendJsonAsync(HttpMethod.Put, "/api/v1" + Path, admin.AccessToken, new { language = "de" }, Ct))
            Assert.Equal(HttpStatusCode.OK, put.StatusCode);
        Assert.Equal(forced.Id, await SubtitleAsync("en-US"));
    }
}
