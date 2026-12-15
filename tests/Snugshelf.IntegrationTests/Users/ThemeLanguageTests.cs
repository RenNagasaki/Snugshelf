using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Snugshelf.Core.Data;
using Snugshelf.Core.Entities;
using Snugshelf.IntegrationTests.Auth;
using Snugshelf.IntegrationTests.Database;
using Snugshelf.IntegrationTests.Metadata;
using Snugshelf.IntegrationTests.Playback;
using Snugshelf.IntegrationTests.Postgres;
using Snugshelf.Server.Tests;
using Snugshelf.Server.Users;

namespace Snugshelf.IntegrationTests.Users;

/// <summary>
/// The theme music option (D162): <c>PUT /users/me/theme-language</c>, <c>themeOwnLanguage</c> in <c>/users/me</c> (null in
/// the admin lists) and the event <c>theme-language</c> for the own user only. Both providers.
/// </summary>
public sealed class ThemeLanguageTests(PostgresFixture postgres)
{
    private const string Path = "/users/me/theme-language";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static async Task<UserView> MeAsync(ItemHost host, Guid user) =>
        await host.ReadAsync<UserView>(await host.SendAsync(HttpMethod.Get, "/users/me", userId: user));

    private static async Task<ThemeLanguageView> PutAsync(ItemHost host, bool ownLanguage, Guid user) =>
        await host.ReadAsync<ThemeLanguageView>(await host.SendAsync(HttpMethod.Put, Path, new { ownLanguage }, user));

    private static async Task<bool> StoredAsync(ItemHost host, Guid user)
    {
        await using var db = await host.ContextAsync();
        return await db.Users.AsNoTracking().Where(u => u.Id == user).Select(u => u.ThemeOwnLanguage).SingleAsync(Ct);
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

    private static async Task<bool> NextEventAsync(SseReader reader)
    {
        var item = await reader.ReadEventAsync(Ct);
        Assert.Equal("theme-language", item.Event);
        return JsonDocument.Parse(item.Data!).RootElement.GetProperty("ownLanguage").GetBoolean();
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task The_option_starts_off_is_stored_and_returned(DatabaseKind kind)
    {
        await using var host = await ItemHost.StartAsync(kind, postgres);
        var user = await host.AddUserAsync();
        Assert.False((await MeAsync(host, user)).ThemeOwnLanguage);

        Assert.Equal(new ThemeLanguageView(true), await PutAsync(host, true, user));
        Assert.True(await StoredAsync(host, user));
        Assert.True((await MeAsync(host, user)).ThemeOwnLanguage);

        Assert.Equal(new ThemeLanguageView(false), await PutAsync(host, false, user));
        Assert.False(await StoredAsync(host, user));
        Assert.False((await MeAsync(host, user)).ThemeOwnLanguage);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task A_missing_value_or_body_is_400_and_keeps_the_option(DatabaseKind kind)
    {
        await using var host = await ItemHost.StartAsync(kind, postgres);
        var user = await host.AddUserAsync();
        await PutAsync(host, true, user);

        foreach (var body in new[] { "{}", "{\"ownLanguage\":null}", "" })
        {
            var request = new HttpRequestMessage(HttpMethod.Put, "/api/v1" + Path);
            request.Headers.Authorization = TestAuth.User(user);
            request.Content = new StringContent(body, MediaTypeHeaderValue.Parse("application/json"));
            using var response = await host.Client.SendAsync(request, Ct);
            Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
            Assert.Equal("request.invalid", await ItemHost.CodeAsync(response));
        }

        Assert.True(await StoredAsync(host, user));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task The_event_reaches_only_the_own_user_and_admin_lists_carry_no_option(DatabaseKind kind)
    {
        await using var host = await ItemHost.StartAsync(kind, postgres);
        var a = await host.AddUserAsync();
        var b = await host.AddUserAsync();
        var admin = await host.AddUserAsync(UserRole.Admin);
        using var aEvents = await EventsAsync(host, a);
        using var bEvents = await EventsAsync(host, b);
        using var adminEvents = await EventsAsync(host, admin);

        await PutAsync(host, true, a);
        Assert.True(await NextEventAsync(aEvents));

        await PutAsync(host, false, b);
        await PutAsync(host, true, admin);
        Assert.False(await NextEventAsync(bEvents));
        Assert.True(await NextEventAsync(adminEvents));

        var single = await host.ReadAsync<UserView>(await host.SendAsync(HttpMethod.Get, $"/users/{a}"));
        Assert.Null(single.ThemeOwnLanguage);
        var list = await host.ReadAsync<List<UserView>>(await host.SendAsync(HttpMethod.Get, "/users"));
        Assert.Contains(list, u => u.Id == a);
        Assert.All(list, u => Assert.Null(u.ThemeOwnLanguage));
    }
}
