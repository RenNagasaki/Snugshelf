using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Snugshelf.Core.Data;
using Snugshelf.Core.Entities;
using Snugshelf.IntegrationTests.Database;
using Snugshelf.IntegrationTests.Metadata;
using Snugshelf.IntegrationTests.Postgres;
using Snugshelf.Server.Tests;
using Snugshelf.Server.Users;

namespace Snugshelf.IntegrationTests.Users;

/// <summary>
/// Own home shelves (VIEWS.md 8.2 <c>settings/sections</c>): <c>GET</c>/<c>PUT /users/me/home-shelves</c> on
/// <c>User.Sections</c>, the <c>stored</c> flag, unknown keys kept, missing known keys appended in default order and the
/// event <c>home-shelves</c> for the own user only. Both providers.
/// </summary>
public sealed class HomeShelvesTests(PostgresFixture postgres)
{
    private const string Path = "/users/me/home-shelves";

    private static readonly string[] DefaultOrder =
        ["featured", "continue-watching", "recommendations", "recently-added", "surprise", "next-up", "watchlist", "soon-deleted"];

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static string[] Rows(IEnumerable<(string Key, bool On)> shelves) => [.. shelves.Select(s => $"{s.Key}={(s.On ? "on" : "off")}")];

    private static string[] Rows(HomeShelvesView view) => Rows(view.Shelves.Select(s => (s.Key, s.On)));

    private static async Task<HomeShelvesView> GetAsync(ItemHost host, Guid user) =>
        await host.ReadAsync<HomeShelvesView>(await host.SendAsync(HttpMethod.Get, Path, userId: user));

    private static async Task<HomeShelvesView> PutAsync(ItemHost host, Guid user, params (string Key, bool On)[] shelves) =>
        await host.ReadAsync<HomeShelvesView>(await host.SendAsync(HttpMethod.Put, Path, new { shelves = shelves.Select(s => new { key = s.Key, on = s.On }) }, user));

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

    private static async Task<string[]> NextShelvesEventAsync(SseReader reader)
    {
        var item = await reader.ReadEventAsync(Ct);
        Assert.Equal("home-shelves", item.Event);
        return Rows(JsonDocument.Parse(item.Data!).RootElement.GetProperty("shelves").EnumerateArray()
            .Select(e => (e.GetProperty("key").GetString()!, e.GetProperty("on").GetBoolean())));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Nothing_stored_is_the_default_order_all_on(DatabaseKind kind)
    {
        await using var host = await ItemHost.StartAsync(kind, postgres);
        var user = await host.AddUserAsync();

        var view = await GetAsync(host, user);

        Assert.False(view.Stored);
        Assert.Equal(DefaultOrder.Select(k => $"{k}=on"), Rows(view));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task The_full_list_round_trips_with_its_order_and_switches(DatabaseKind kind)
    {
        await using var host = await ItemHost.StartAsync(kind, postgres);
        var user = await host.AddUserAsync();
        (string, bool)[] shelves =
        [
            ("soon-deleted", true), ("watchlist", false), ("next-up", true), ("surprise", false),
            ("recently-added", true), ("recommendations", false), ("continue-watching", true), ("featured", false),
        ];
        string[] expected = ["soon-deleted=on", "watchlist=off", "next-up=on", "surprise=off", "recently-added=on", "recommendations=off", "continue-watching=on", "featured=off"];

        var put = await PutAsync(host, user, shelves);
        var get = await GetAsync(host, user);

        Assert.True(put.Stored);
        Assert.Equal(expected, Rows(put));
        Assert.True(get.Stored);
        Assert.Equal(expected, Rows(get));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Unknown_keys_are_kept_and_missing_known_keys_follow_in_default_order(DatabaseKind kind)
    {
        await using var host = await ItemHost.StartAsync(kind, postgres);
        var user = await host.AddUserAsync();

        await PutAsync(host, user, ("watchlist", false), ("app:queue", true), ("recently-added", true), ("org-example:news", false));
        var view = await GetAsync(host, user);

        Assert.True(view.Stored);
        Assert.Equal(
            [
                "watchlist=off", "app:queue=on", "recently-added=on", "org-example:news=off",
                "featured=on", "continue-watching=on", "recommendations=on", "surprise=on", "next-up=on", "soon-deleted=on",
            ],
            Rows(view));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task An_empty_list_is_stored_and_reads_as_the_default_order(DatabaseKind kind)
    {
        await using var host = await ItemHost.StartAsync(kind, postgres);
        var user = await host.AddUserAsync();

        var put = await PutAsync(host, user);

        Assert.True(put.Stored);
        Assert.Equal(DefaultOrder.Select(k => $"{k}=on"), Rows(await GetAsync(host, user)));
        Assert.True((await GetAsync(host, user)).Stored);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Sixty_four_entries_of_a_hundred_characters_fit_the_column(DatabaseKind kind)
    {
        await using var host = await ItemHost.StartAsync(kind, postgres);
        var user = await host.AddUserAsync();
        var shelves = Enumerable.Range(0, HomeShelfRules.MaxShelves)
            .Select(i => (i.ToString("D2", null) + new string('k', HomeShelfRules.MaxKeyLength - 2), i % 2 == 0)).ToArray();

        await PutAsync(host, user, shelves);
        var view = await GetAsync(host, user);

        Assert.Equal([.. Rows(shelves), .. DefaultOrder.Select(k => $"{k}=on")], Rows(view));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task A_value_in_the_column_that_is_no_valid_list_reads_as_nothing_stored(DatabaseKind kind)
    {
        await using var host = await ItemHost.StartAsync(kind, postgres);
        var user = await host.AddUserAsync();
        await using (var db = await host.ContextAsync())
        {
            await db.Users.Where(u => u.Id == user).ExecuteUpdateAsync(u => u.SetProperty(x => x.Sections, """[{"key":"featured","on":true},{"key":"featured","on":false}]"""), Ct);
        }

        var view = await GetAsync(host, user);

        Assert.False(view.Stored);
        Assert.Equal(DefaultOrder.Select(k => $"{k}=on"), Rows(view));
    }

    public static TheoryData<DatabaseKind, string> InvalidBodies()
    {
        var tooMany = JsonSerializer.Serialize(new { shelves = Enumerable.Range(0, HomeShelfRules.MaxShelves + 1).Select(i => new { key = $"k{i}", on = true }) });
        var tooLong = JsonSerializer.Serialize(new { shelves = new[] { new { key = new string('a', HomeShelfRules.MaxKeyLength + 1), on = true } } });
        string[] bodies =
        [
            tooMany, tooLong,
            """{"shelves":[{"key":"featured","on":true},{"key":"featured","on":false}]}""",
            """{"shelves":[{"key":"Featured","on":true}]}""",
            """{"shelves":[{"key":"app.queue","on":true}]}""",
            """{"shelves":[{"key":"a b","on":true}]}""",
            """{"shelves":[{"key":"a\n","on":true}]}""",
            """{"shelves":[{"key":"","on":true}]}""",
            """{"shelves":[{"on":true}]}""",
            """{"shelves":[{"key":"featured"}]}""",
            """{"shelves":[{"key":"featured","on":null}]}""",
            """{"shelves":[null]}""",
            """{"shelves":null}""",
            """{}""",
            "",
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
    public async Task An_invalid_list_is_400_and_keeps_the_stored_shelves(DatabaseKind kind, string body)
    {
        await using var host = await ItemHost.StartAsync(kind, postgres);
        var user = await host.AddUserAsync();
        await PutAsync(host, user, ("watchlist", false));
        using var reader = await EventsAsync(host, user);

        using var request = new HttpRequestMessage(HttpMethod.Put, "/api/v1" + Path);
        request.Headers.Authorization = TestAuth.User(user);
        if (body.Length > 0)
            request.Content = new StringContent(body, MediaTypeHeaderValue.Parse("application/json"));
        using var response = await host.Client.SendAsync(request, Ct);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal("request.invalid", await ItemHost.CodeAsync(response));
        Assert.Equal("watchlist=off", Rows(await GetAsync(host, user))[0]);
        // A rejected change publishes nothing: the next event is the one of the following valid change.
        await PutAsync(host, user, ("featured", false));
        Assert.Equal("featured=off", (await NextShelvesEventAsync(reader))[0]);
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

        await PutAsync(host, a, ("next-up", false), ("app:queue", true));
        Assert.Equal(
            ["next-up=off", "app:queue=on", "featured=on", "continue-watching=on", "recommendations=on", "recently-added=on", "surprise=on", "watchlist=on", "soon-deleted=on"],
            await NextShelvesEventAsync(aEvents));

        // B and the admin see their own change first: A's event never reached them.
        await PutAsync(host, b, ("watchlist", false));
        await PutAsync(host, admin, ("soon-deleted", false));
        Assert.Equal("watchlist=off", (await NextShelvesEventAsync(bEvents))[0]);
        Assert.Equal("soon-deleted=off", (await NextShelvesEventAsync(adminEvents))[0]);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Each_user_has_own_shelves(DatabaseKind kind)
    {
        await using var host = await ItemHost.StartAsync(kind, postgres);
        var a = await host.AddUserAsync();
        var b = await host.AddUserAsync();

        await PutAsync(host, a, ("featured", false));

        Assert.Equal("featured=off", Rows(await GetAsync(host, a))[0]);
        var other = await GetAsync(host, b);
        Assert.False(other.Stored);
        Assert.Equal(DefaultOrder.Select(k => $"{k}=on"), Rows(other));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Both_operations_need_a_sign_in(DatabaseKind kind)
    {
        await using var host = await ItemHost.StartAsync(kind, postgres);

        using var get = await host.Client.GetAsync("/api/v1" + Path, Ct);
        using var put = await host.Client.PutAsync("/api/v1" + Path, new StringContent("""{"shelves":[]}""", MediaTypeHeaderValue.Parse("application/json")), Ct);

        Assert.Equal(HttpStatusCode.Unauthorized, get.StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, put.StatusCode);
    }
}
