using System.Net;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Snugshelf.Core.Data;
using Snugshelf.Core.Entities;
using Snugshelf.Core.Items;
using Snugshelf.Core.Notifications;
using Snugshelf.IntegrationTests.Database;
using Snugshelf.IntegrationTests.Metadata;
using Snugshelf.IntegrationTests.Postgres;
using Snugshelf.IntegrationTests.Views;
using Snugshelf.LibraryTypes.Video;
using Snugshelf.Server.Tests;

namespace Snugshelf.IntegrationTests.Addons;

/// <summary>
/// Addon notification kinds (D168, plan m8-ext-library-types T4) with the Library fixture's <c>new-book</c>: published
/// through <c>IAddonNotifications</c>, listed with its own line in German and English, labelled from the addon's
/// <c>notificationKinds.new-book</c> in the prefs switches and the <c>settings/notifications</c> view, switched off by the prefs, hidden
/// with an invisible target, refused when no addon registered the kind, and while the addon is disabled neither listed
/// nor counted with its switch kept across a core pref change (ADDONS.md 9.2). Both providers.
/// </summary>
public sealed class AddonNotificationTests(PostgresFixture postgres)
{
    private const string NewBook = "org.example.books:new-book";

    private const string YouTubeVideo = AddonFixtures.YouTubeId + ":video";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private sealed record NotifyResult(bool Created);

    private static async Task<bool> NotifyAsync(ItemHost host, Guid user, Guid item, string title, string dedupeKey) =>
        (await host.ReadAsync<NotifyResult>(await host.AddonAsync(HttpMethod.Post, AddonFixture.Library.Id, "books/notify",
            new { userId = user, itemId = item, title, dedupeKey }))).Created;

    private static async Task<JsonElement> GetAsync(ItemHost host, Guid user, string path, string language)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, "/api/v1" + path);
        request.Headers.Authorization = TestAuth.User(user);
        request.Headers.AcceptLanguage.ParseAdd(language);
        using var response = await host.Client.SendAsync(request, Ct);
        var body = await response.Content.ReadAsStringAsync(Ct);
        Assert.True(response.StatusCode == HttpStatusCode.OK, body);
        return JsonDocument.Parse(body).RootElement.Clone();
    }

    private static async Task<JsonElement> PutPrefsAsync(ItemHost host, Guid user, params string[] off)
    {
        var response = await host.SendAsync(HttpMethod.Put, "/users/me/notification-prefs", new { off }, user);
        var body = await response.Content.ReadAsStringAsync(Ct);
        Assert.True(response.StatusCode == HttpStatusCode.OK, body);
        return JsonDocument.Parse(body).RootElement.Clone();
    }

    private static List<(string?, string?, bool)> Switches(JsonElement prefs) =>
    [
        .. prefs.GetProperty("switches").EnumerateArray()
            .Select(s => (s.GetProperty("kind").GetString(), s.GetProperty("label").GetString(), s.GetProperty("on").GetBoolean()))
            .Where(s => s.Item1 is "request-available" or NewBook),
    ];

    private static List<(string?, string?)> Options(JsonNode? node) => node switch
    {
        JsonObject o when o["options"] is JsonArray options =>
            [.. options.Select(x => (x!["value"]?.GetValue<string>(), x["label"]?.GetValue<string>()))],
        JsonObject o => [.. o.SelectMany(p => Options(p.Value))],
        JsonArray a => [.. a.SelectMany(Options)],
        _ => [],
    };

    private static string[] Strings(JsonElement array) => [.. array.EnumerateArray().Select(e => e.GetString()!)];

    private static async Task SetEnabledAsync(ItemHost host, bool enabled) =>
        Assert.Equal(HttpStatusCode.OK, (await host.SendAsync(HttpMethod.Put, $"/addons/{AddonFixture.Library.Id}/enabled", new { enabled })).StatusCode);

    /// <summary>A movie library the new user sees with one item, and one the user does not see with one item.</summary>
    private static async Task<(Guid User, Guid Visible, Guid Hidden)> SceneAsync(ItemHost host)
    {
        var shown = await host.CreateLibraryAsync("Shown", ItemHost.Movies, host.Folder("shown"));
        var other = await host.CreateLibraryAsync("Other", ItemHost.Movies, host.Folder("other"));
        var visible = await host.AddItemAsync(shown.Id, VideoKinds.Movie, "Dune");
        var hidden = await host.AddItemAsync(other.Id, VideoKinds.Movie, "Heat");
        var user = await host.AddUserAsync();
        await using (var db = await host.ContextAsync())
        {
            db.UserLibraryAccess.Add(new UserLibraryAccess { UserId = user, LibraryId = shown.Id });
            await db.SaveChangesAsync(Ct);
        }
        host.Host.Services.GetRequiredService<IItemVisibilityCache>().InvalidateUser(user);
        return (user, visible.Id, hidden.Id);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task A_book_notification_is_listed_with_its_own_line_and_follows_the_switch(DatabaseKind kind)
    {
        await using var host = await AddonFixtures.StartWithAsync(kind, postgres, AddonFixture.Library);
        var (user, visible, _) = await SceneAsync(host);

        Assert.True(await NotifyAsync(host, user, visible, "Dune", "book:1"));

        var german = await GetAsync(host, user, "/notifications", "de");
        var entry = Assert.Single(german.GetProperty("items").EnumerateArray());
        Assert.Equal((NewBook, "Dune", "Neues Buch in deinem Regal: Dune", visible.ToString("D"), 1),
            (entry.GetProperty("kind").GetString(), entry.GetProperty("title").GetString(), entry.GetProperty("text").GetString(),
                entry.GetProperty("target").GetProperty("itemId").GetString(), german.GetProperty("unread").GetInt32()));
        var created = entry.GetProperty("details").GetProperty("created").GetString();
        Assert.Equal(DateTimeOffset.Parse(entry.GetProperty("createdAt").GetString()!, System.Globalization.CultureInfo.InvariantCulture).ToString("yyyy-MM-dd", null), created);
        var english = Assert.Single((await GetAsync(host, user, "/notifications", "en")).GetProperty("items").EnumerateArray());
        Assert.Equal("New book on your shelf: Dune", english.GetProperty("text").GetString());

        var prefs = await GetAsync(host, user, "/users/me/notification-prefs", "de");
        Assert.Equal([.. NotificationKinds.Core, YouTubeVideo, NewBook], Strings(prefs.GetProperty("kinds")));
        Assert.Equal([("request-available", "Erfüllte Anfragen", true), (NewBook, "Neues Buch", true)], Switches(prefs));

        var off = await PutPrefsAsync(host, user, NewBook);
        Assert.Equal([NewBook], Strings(off.GetProperty("off")));
        Assert.False(await NotifyAsync(host, user, visible, "Dune II", "book:2"));
        Assert.Single((await GetAsync(host, user, "/notifications", "en")).GetProperty("items").EnumerateArray());
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task The_book_kind_is_labelled_from_the_addon_translation_in_the_prefs_and_the_notification_settings(DatabaseKind kind)
    {
        await using var host = await AddonFixtures.StartWithAsync(kind, postgres, AddonFixture.Library);
        var user = await host.AddUserAsync();
        var kit = await ViewTestKit.CreateAsync(host.Host, host.Client, TestAuth.Admin(host.AdminId));

        foreach (var (language, requests, book) in new[] { ("de", "Erfüllte Anfragen", "Neues Buch"), ("en", "Fulfilled requests", "New book") })
        {
            Assert.Equal([("request-available", requests, true), (NewBook, book, true)],
                Switches(await GetAsync(host, user, "/users/me/notification-prefs", language)));
            var settings = await kit.GetAsync("settings/notifications", KitCatalogue.Full, new KitUser(user, false), language);
            Assert.Equal([("request-available", requests), (NewBook, book)],
                Options(settings).Where(o => o.Item1 is "request-available" or NewBook));
        }
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task A_book_notification_whose_item_the_user_cannot_see_is_neither_listed_nor_counted(DatabaseKind kind)
    {
        await using var host = await AddonFixtures.StartWithAsync(kind, postgres, AddonFixture.Library);
        var (user, _, hidden) = await SceneAsync(host);

        Assert.True(await NotifyAsync(host, user, hidden, "Heat", "book:hidden"));

        var page = await GetAsync(host, user, "/notifications", "en");
        Assert.Equal((0, 0), (page.GetProperty("items").GetArrayLength(), page.GetProperty("unread").GetInt32()));
        await using var db = await host.ContextAsync();
        Assert.Equal(NewBook, (await db.UserNotifications.AsNoTracking().SingleAsync(n => n.UserId == user, Ct)).Kind);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task The_publisher_refuses_a_kind_no_available_addon_registered(DatabaseKind kind)
    {
        await using var host = await AddonFixtures.StartWithAsync(kind, postgres, AddonFixture.Library);
        var user = await host.AddUserAsync();
        var publisher = host.Host.Services.GetRequiredService<INotificationPublisher>();

        foreach (var unknown in new[] { "org.example.books:old-book", "org.example.other:new-book", "made-up" })
        {
            var refused = await Assert.ThrowsAsync<InvalidOperationException>(() => publisher.PublishAsync(new NotificationDraft(user, unknown, "x"), Ct));
            Assert.Equal($"The notification kind '{unknown}' is not registered.", refused.Message);
        }
        await SetEnabledAsync(host, false);
        await Assert.ThrowsAsync<InvalidOperationException>(() => publisher.PublishAsync(new NotificationDraft(user, NewBook, "x"), Ct));

        await using var db = await host.ContextAsync();
        Assert.False(await db.UserNotifications.AnyAsync(n => n.UserId == user, Ct));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task While_the_addon_is_disabled_its_notifications_are_hidden_and_its_switch_survives_a_core_change(DatabaseKind kind)
    {
        await using var host = await AddonFixtures.StartWithAsync(kind, postgres, AddonFixture.Library);
        var (user, visible, _) = await SceneAsync(host);
        Assert.True(await NotifyAsync(host, user, visible, "Dune", "book:1"));
        await PutPrefsAsync(host, user, NotificationKinds.EpisodeAired, NewBook);

        await SetEnabledAsync(host, false);

        var hidden = await GetAsync(host, user, "/notifications", "en");
        Assert.Equal((0, 0), (hidden.GetProperty("items").GetArrayLength(), hidden.GetProperty("unread").GetInt32()));
        var prefs = await GetAsync(host, user, "/users/me/notification-prefs", "en");
        Assert.Equal([.. NotificationKinds.Core, YouTubeVideo], Strings(prefs.GetProperty("kinds")));
        Assert.Equal([NotificationKinds.EpisodeAired], Strings(prefs.GetProperty("off")));
        Assert.Equal([NotificationKinds.Recommendation], Strings((await PutPrefsAsync(host, user, NotificationKinds.Recommendation)).GetProperty("off")));
        var unknown = await host.SendAsync(HttpMethod.Put, "/users/me/notification-prefs", new { off = new[] { NewBook } }, user);
        Assert.Equal((HttpStatusCode.BadRequest, "request.invalid"), (unknown.StatusCode, await ItemHost.CodeAsync(unknown)));
        await using (var db = await host.ContextAsync())
        {
            var stored = await db.Users.AsNoTracking().Where(u => u.Id == user).Select(u => u.NotificationPrefs).SingleAsync(Ct);
            Assert.Equal([NotificationKinds.Recommendation, NewBook], NotificationPrefsJson.Stored(stored));
        }

        await SetEnabledAsync(host, true);

        var back = await GetAsync(host, user, "/notifications", "en");
        var entry = Assert.Single(back.GetProperty("items").EnumerateArray());
        Assert.Equal((NewBook, "New book on your shelf: Dune", 1),
            (entry.GetProperty("kind").GetString(), entry.GetProperty("text").GetString(), back.GetProperty("unread").GetInt32()));
        Assert.Equal([NotificationKinds.Recommendation, NewBook],
            Strings((await GetAsync(host, user, "/users/me/notification-prefs", "en")).GetProperty("off")));
        Assert.False(await NotifyAsync(host, user, visible, "Dune II", "book:2"));
    }
}
