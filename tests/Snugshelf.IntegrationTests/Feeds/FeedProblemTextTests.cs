using System.Net;
using System.Text;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Snugshelf.Core.Data;
using Snugshelf.Core.Entities;
using Snugshelf.IntegrationTests.Database;
using Snugshelf.IntegrationTests.Metadata;
using Snugshelf.IntegrationTests.Postgres;
using Snugshelf.Server.Tests;

namespace Snugshelf.IntegrationTests.Feeds;

/// <summary>
/// Server-localized problems of the feed follows, entries and states (D173, VIEWS.md 9.3): the <c>detail</c> of a site key
/// with an argument and of a default in German and English by <c>User.Locale</c> and by <c>Accept-Language</c>. The host
/// has no feed source, so the follow sites before the source call answer. Both providers.
/// </summary>
public sealed class FeedProblemTextTests(PostgresFixture postgres)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private const string LengthDe = "Gib 1 bis 2048 Zeichen ohne Zeilenumbrüche oder Steuerzeichen ein.";
    private const string LengthEn = "Enter 1 to 2048 characters without line breaks or control characters.";
    private const string EntryGoneDe = "Diesen Feed-Eintrag gibt es nicht mehr. Lade die Seite neu.";
    private const string EntryGoneEn = "This feed entry no longer exists. Reload the page.";

    private sealed record Problem(HttpStatusCode Status, string? Code, string? Detail);

    private static async Task<(Guid Library, Guid German, Guid English, Guid Unset)> SeedAsync(ItemHost host)
    {
        var library = await host.CreateLibraryAsync("Movies", ItemHost.Movies, host.Folder("movies"));
        var users = new List<Guid>();
        foreach (var locale in new[] { "de", "en", null })
        {
            var user = await host.AddUserAsync();
            await using var db = await host.ContextAsync();
            await db.Users.Where(u => u.Id == user).ExecuteUpdateAsync(u => u.SetProperty(x => x.Locale, locale), Ct);
            db.UserLibraryAccess.Add(new UserLibraryAccess { UserId = user, LibraryId = library.Id });
            await db.SaveChangesAsync(Ct);
            users.Add(user);
        }
        return (library.Id, users[0], users[1], users[2]);
    }

    private static async Task<Problem> SendAsync(ItemHost host, HttpMethod method, string path, object? body, Guid user, string? language = null)
    {
        using var request = new HttpRequestMessage(method, "/api/v1" + path)
        {
            Content = body is null ? null : new StringContent(JsonSerializer.Serialize(body), Encoding.UTF8, "application/json"),
        };
        request.Headers.Authorization = TestAuth.User(user);
        if (language is not null)
            request.Headers.AcceptLanguage.ParseAdd(language);
        using var response = await host.Client.SendAsync(request, Ct);
        var root = JsonDocument.Parse(await response.Content.ReadAsStringAsync(Ct)).RootElement;
        string? Read(string name) => root.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;
        return new Problem(response.StatusCode, Read("code"), Read("detail"));
    }

    private static Task<Problem> FollowAsync(ItemHost host, Guid library, Guid user, string input, string? language = null) =>
        SendAsync(host, HttpMethod.Post, $"/libraries/{library}/feeds", new { input }, user, language);

    private static Task<Problem> PlayUnknownAsync(ItemHost host, Guid user, string? language = null) =>
        SendAsync(host, HttpMethod.Get, $"/feeds/entries/{Guid.NewGuid()}/play", null, user, language);

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task A_site_key_with_an_argument_follows_the_user_language_before_the_header(DatabaseKind kind)
    {
        await using var host = await ItemHost.StartAsync(kind, postgres);
        var (library, german, english, unset) = await SeedAsync(host);
        var tooLong = new string('x', 2049);

        var byLocale = await FollowAsync(host, library, german, tooLong, "en");
        var localeBeatsHeader = await FollowAsync(host, library, english, tooLong, "de");
        var headerGerman = await FollowAsync(host, library, unset, tooLong, "de");
        var headerEnglish = await FollowAsync(host, library, unset, tooLong, "en");
        var state = await SendAsync(host, HttpMethod.Put, $"/feeds/entries/{Guid.NewGuid()}/state", new { positionSeconds = 604801 }, german);
        var noSource = await FollowAsync(host, library, english, "feed:1");

        Assert.Equal(new Problem(HttpStatusCode.BadRequest, "feed.input_invalid", LengthDe), byLocale);
        Assert.Equal(LengthEn, localeBeatsHeader.Detail);
        Assert.Equal(LengthDe, headerGerman.Detail);
        Assert.Equal(LengthEn, headerEnglish.Detail);
        Assert.Equal(new Problem(HttpStatusCode.BadRequest, "request.invalid",
            "Die App hat keinen Gesehen-Status oder eine Position außerhalb von 0 bis 604800 Sekunden geschickt. Aktualisiere die App."), state);
        Assert.Equal(new Problem(HttpStatusCode.Conflict, "feature.unavailable",
            "No feed source for this shelf is available right now. Try again later or ask an admin."), noSource);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task A_default_text_follows_the_user_language_before_the_header(DatabaseKind kind)
    {
        await using var host = await ItemHost.StartAsync(kind, postgres);
        var (_, german, english, unset) = await SeedAsync(host);

        var byLocale = await PlayUnknownAsync(host, german, "en");
        var localeBeatsHeader = await PlayUnknownAsync(host, english, "de");
        var headerGerman = await PlayUnknownAsync(host, unset, "de");
        var headerEnglish = await PlayUnknownAsync(host, unset, "en");

        Assert.Equal(new Problem(HttpStatusCode.NotFound, "feed.not_found", EntryGoneDe), byLocale);
        Assert.Equal(EntryGoneEn, localeBeatsHeader.Detail);
        Assert.Equal(EntryGoneDe, headerGerman.Detail);
        Assert.Equal(EntryGoneEn, headerEnglish.Detail);
    }
}
