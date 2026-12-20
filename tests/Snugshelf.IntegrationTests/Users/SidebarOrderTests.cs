using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Snugshelf.Core.Data;
using Snugshelf.Core.Entities;
using Snugshelf.Core.Playback;
using Snugshelf.IntegrationTests.Auth;
using Snugshelf.IntegrationTests.Database;
using Snugshelf.IntegrationTests.Devices;
using Snugshelf.IntegrationTests.Metadata;
using Snugshelf.IntegrationTests.Postgres;
using Snugshelf.Server.Api;
using Snugshelf.Server.Tests;
using Snugshelf.Server.Users;

namespace Snugshelf.IntegrationTests.Users;

/// <summary>
/// Own sidebar order (D150): <c>PUT /users/me/sidebar-order</c>, <c>sidebarOrder</c> in <c>/users/me</c> and the event
/// <c>sidebar-order</c> for the own user only. Both providers.
/// </summary>
public sealed class SidebarOrderTests(PostgresFixture postgres)
{
    private const string Path = "/users/me/sidebar-order";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static async Task<IReadOnlyList<string>?> StoredAsync(ItemHost host, Guid user) =>
        (await host.ReadAsync<UserView>(await host.SendAsync(HttpMethod.Get, "/users/me", userId: user))).SidebarOrder;

    private static async Task<IReadOnlyList<string>> PutAsync(ItemHost host, Guid user, object body) =>
        (await host.ReadAsync<SidebarOrderView>(await host.SendAsync(HttpMethod.Put, Path, body, user))).Order;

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

    private static async Task<string[]> NextOrderEventAsync(SseReader reader)
    {
        var item = await reader.ReadEventAsync(Ct);
        Assert.Equal("sidebar-order", item.Event);
        return JsonDocument.Parse(item.Data!).RootElement.GetProperty("order").EnumerateArray().Select(e => e.GetString()!).ToArray();
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task The_order_round_trips_and_an_empty_list_restores_the_default(DatabaseKind kind)
    {
        await using var host = await ItemHost.StartAsync(kind, postgres);
        var user = await host.AddUserAsync();
        var library = Guid.CreateVersion7();
        string[] order = ["playlists", "home", $"library:{library}"];

        Assert.Equal([], await StoredAsync(host, user));
        Assert.Equal(order, await PutAsync(host, user, new { order }));
        Assert.Equal(order, await StoredAsync(host, user));

        Assert.Equal([], await PutAsync(host, user, new { order = Array.Empty<string>() }));
        Assert.Equal([], await StoredAsync(host, user));
        await using var db = await host.ContextAsync();
        Assert.Null((await db.Users.AsNoTracking().SingleAsync(u => u.Id == user, Ct)).SidebarOrder);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task The_limit_of_200_keys_of_200_characters_fits_the_column(DatabaseKind kind)
    {
        await using var host = await ItemHost.StartAsync(kind, postgres);
        var user = await host.AddUserAsync();
        var order = Enumerable.Range(0, SidebarOrderRules.MaxKeys).Select(i => i.ToString("D3", null) + new string('k', SidebarOrderRules.MaxKeyLength - 3)).ToArray();

        Assert.Equal(order, await PutAsync(host, user, new { order }));
        Assert.Equal(order, await StoredAsync(host, user));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Playback_preferences_and_the_order_never_touch_each_other(DatabaseKind kind)
    {
        await using var host = await ItemHost.StartAsync(kind, postgres);
        var user = await host.AddUserAsync();
        var prefs = new PlaybackPrefs(AudioLang: "ger", SubtitleMode: SubtitleMode.Forced);
        await host.ReadAsync<UserView>(await host.SendAsync(HttpMethod.Put, "/users/me", new { playbackPrefs = prefs }, user));

        await PutAsync(host, user, new { order = new[] { "discover", "home" } });
        var me = await host.ReadAsync<UserView>(await host.SendAsync(HttpMethod.Get, "/users/me", userId: user));
        Assert.Equal(prefs, me.PlaybackPrefs);

        var updated = await host.ReadAsync<UserView>(await host.SendAsync(HttpMethod.Put, "/users/me", new { playbackPrefs = PlaybackPrefs.Empty }, user));
        Assert.Equal(["discover", "home"], updated.SidebarOrder);
        Assert.Equal(["discover", "home"], await StoredAsync(host, user));
    }

    public static TheoryData<DatabaseKind, string> InvalidBodies()
    {
        var tooMany = JsonSerializer.Serialize(new { order = Enumerable.Range(0, SidebarOrderRules.MaxKeys + 1).Select(i => $"k{i}") });
        var tooLong = JsonSerializer.Serialize(new { order = new[] { new string('a', SidebarOrderRules.MaxKeyLength + 1) } });
        string[] bodies =
        [
            tooMany, tooLong, """{"order":["Home"]}""", """{"order":["a b"]}""", """{"order":["-x"]}""", """{"order":["home","home"]}""",
            """{"order":[null]}""", """{"order":[""]}""", """{}""", """{"order":null}""", "",
        ];
        var data = new TheoryData<DatabaseKind, string>();
        foreach (var kind in new[] { DatabaseKind.Postgres, DatabaseKind.Sqlite })
        {
            foreach (var body in bodies)
                data.Add(kind, body);
        }
        return data;
    }

    [Theory]
    [MemberData(nameof(InvalidBodies))]
    public async Task An_invalid_order_is_400_and_keeps_the_stored_order(DatabaseKind kind, string body)
    {
        await using var host = await ItemHost.StartAsync(kind, postgres);
        var user = await host.AddUserAsync();
        await PutAsync(host, user, new { order = new[] { "home" } });
        using var reader = await EventsAsync(host, user);

        using var request = new HttpRequestMessage(HttpMethod.Put, "/api/v1" + Path);
        request.Headers.Authorization = TestAuth.User(user);
        if (body.Length > 0)
            request.Content = new StringContent(body, MediaTypeHeaderValue.Parse("application/json"));
        using var response = await host.Client.SendAsync(request, Ct);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal("request.invalid", await ItemHost.CodeAsync(response));
        Assert.Equal(["home"], await StoredAsync(host, user));
        // A rejected change publishes nothing: the next event is the one of the following valid change.
        await PutAsync(host, user, new { order = new[] { "discover" } });
        Assert.Equal(["discover"], await NextOrderEventAsync(reader));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task A_guest_sets_its_own_order(DatabaseKind kind)
    {
        await using var host = await ItemHost.StartAsync(kind, postgres);
        var guest = await host.AddUserAsync();
        await using (var db = await host.ContextAsync())
        {
            await db.Users.Where(u => u.Id == guest).ExecuteUpdateAsync(u => u.SetProperty(x => x.IsGuest, true), Ct);
        }

        Assert.Equal(["playlists"], await PutAsync(host, guest, new { order = new[] { "playlists" } }));
        Assert.Equal(["playlists"], await StoredAsync(host, guest));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task The_event_reaches_only_the_own_user(DatabaseKind kind)
    {
        await using var host = await ItemHost.StartAsync(kind, postgres);
        var a = await host.AddUserAsync();
        var b = await host.AddUserAsync();
        var admin = await host.AddUserAsync(UserRole.Admin);
        using var aEvents = await EventsAsync(host, a);
        using var bEvents = await EventsAsync(host, b);
        using var adminEvents = await EventsAsync(host, admin);

        await PutAsync(host, a, new { order = new[] { "livetv", "home" } });
        Assert.Equal(["livetv", "home"], await NextOrderEventAsync(aEvents));

        // B and the admin see their own change first: A's event never reached them.
        await PutAsync(host, b, new { order = new[] { "b" } });
        await PutAsync(host, admin, new { order = new[] { "admin" } });
        Assert.Equal(["b"], await NextOrderEventAsync(bEvents));
        Assert.Equal(["admin"], await NextOrderEventAsync(adminEvents));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task An_api_key_of_the_user_may_set_the_order(DatabaseKind kind)
    {
        await using var host = await AuthHost.StartAsync(kind, postgres, Ct);
        await host.CreateUserAsync("anna", "correct horse", UserRole.User, Ct);
        var tokens = await host.LoginAsync("anna", "correct horse", Ct);
        var key = await ApiKeyApi.CreateAsync(host, tokens.AccessToken);

        using var response = await host.SendJsonAsync(HttpMethod.Put, "/api/v1" + Path, key.Key, new { order = new[] { "app:queue" } }, Ct);

        Assert.True(response.StatusCode == HttpStatusCode.OK, await response.Content.ReadAsStringAsync(Ct));
        using var me = await host.SendAsync(HttpMethod.Get, "/api/v1/users/me", tokens.AccessToken, Ct);
        Assert.Equal(["app:queue"], JsonDocument.Parse(await me.Content.ReadAsStringAsync(Ct)).RootElement.GetProperty("sidebarOrder").EnumerateArray().Select(e => e.GetString()));
    }
}
