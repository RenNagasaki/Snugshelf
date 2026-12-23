using System.Net;
using System.Text;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Snugshelf.Core.Data;
using Snugshelf.IntegrationTests.Browse;
using Snugshelf.IntegrationTests.Database;
using Snugshelf.IntegrationTests.Metadata;
using Snugshelf.IntegrationTests.Postgres;
using Snugshelf.Server.Tests;

namespace Snugshelf.IntegrationTests.Social;

/// <summary>
/// Server-localized problems of collections, playlists, item state, reviews, recommendations and notifications (D173,
/// VIEWS.md 4.5 and 9.3): the <c>detail</c> of a site key with an argument and of a default in German and English by
/// <c>User.Locale</c> and by <c>Accept-Language</c>, and the <c>errors</c> of the submit targets keyed by the body path
/// their form fields use. User content (review text, note) never shows in a text. Both providers.
/// </summary>
public sealed class SocialProblemTextTests(PostgresFixture postgres)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private sealed record Problem(HttpStatusCode Status, string? Code, string? Detail, IReadOnlyDictionary<string, string> Errors);

    private static async Task<Guid> LocaleAsync(ItemHost host, Guid user, string? locale)
    {
        await using var db = await host.ContextAsync();
        await db.Users.Where(u => u.Id == user).ExecuteUpdateAsync(u => u.SetProperty(x => x.Locale, locale), Ct);
        return user;
    }

    private static async Task<Guid> UserAsync(ItemHost host, string? locale) => await LocaleAsync(host, await host.AddUserAsync(), locale);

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
        var errors = root.TryGetProperty("errors", out var map) && map.ValueKind == JsonValueKind.Object
            ? map.EnumerateObject().ToDictionary(p => p.Name, p => p.Value.GetString()!, StringComparer.Ordinal)
            : new Dictionary<string, string>(StringComparer.Ordinal);
        return new Problem(response.StatusCode, Read("code"), Read("detail"), errors);
    }

    private static readonly string LongReview = new('x', 4001);

    private const string ReviewLengthDe = "Eine Rezension hat 1 bis 4000 Zeichen. Schreib etwas oder kürz deinen Text.";
    private const string ReviewLengthEn = "A review holds 1 to 4000 characters. Write something or shorten your text.";
    private const string NotificationGoneDe = "Diese Benachrichtigung gibt es nicht mehr. Lade die Liste neu.";
    private const string NotificationGoneEn = "This notification no longer exists. Reload the list.";

    private static Task<Problem> SaveReviewAsync(ItemHost host, Guid user, string? language = null) =>
        SendAsync(host, HttpMethod.Put, $"/items/{Guid.NewGuid()}/reviews/me", new { text = LongReview }, user, language);

    private static Task<Problem> MarkUnknownReadAsync(ItemHost host, Guid user, string? language = null) =>
        SendAsync(host, HttpMethod.Post, $"/notifications/{Guid.NewGuid()}/read", null, user, language);

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task A_site_key_with_an_argument_follows_the_user_language_before_the_header(DatabaseKind kind)
    {
        await using var host = await ItemHost.StartAsync(kind, postgres);
        var german = await UserAsync(host, "de");
        var english = await UserAsync(host, "en");
        var unset = await UserAsync(host, null);

        var byLocale = await SaveReviewAsync(host, german);
        var localeBeatsHeader = await SaveReviewAsync(host, english, "de");
        var headerGerman = await SaveReviewAsync(host, unset, "de");
        var headerEnglish = await SaveReviewAsync(host, unset, "en");

        Assert.Equal((HttpStatusCode.BadRequest, "review.text_invalid", ReviewLengthDe), (byLocale.Status, byLocale.Code, byLocale.Detail));
        Assert.Equal(ReviewLengthEn, localeBeatsHeader.Detail);
        Assert.Equal(ReviewLengthDe, headerGerman.Detail);
        Assert.Equal(ReviewLengthEn, headerEnglish.Detail);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task A_default_text_follows_the_user_language_before_the_header(DatabaseKind kind)
    {
        await using var host = await ItemHost.StartAsync(kind, postgres);
        var german = await UserAsync(host, "de");
        var english = await UserAsync(host, "en");
        var unset = await UserAsync(host, null);

        var byLocale = await MarkUnknownReadAsync(host, german);
        var localeBeatsHeader = await MarkUnknownReadAsync(host, english, "de");
        var headerGerman = await MarkUnknownReadAsync(host, unset, "de");
        var headerEnglish = await MarkUnknownReadAsync(host, unset, "en");

        Assert.Equal((HttpStatusCode.NotFound, "notification.not_found", NotificationGoneDe), (byLocale.Status, byLocale.Code, byLocale.Detail));
        Assert.Equal(NotificationGoneEn, localeBeatsHeader.Detail);
        Assert.Equal(NotificationGoneDe, headerGerman.Detail);
        Assert.Equal(NotificationGoneEn, headerEnglish.Detail);
        Assert.Empty(headerEnglish.Errors);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Playlist_and_collection_codes_answer_their_default_texts(DatabaseKind kind)
    {
        await using var host = await ItemHost.StartAsync(kind, postgres);
        var user = await UserAsync(host, "de");

        var playlist = await SendAsync(host, HttpMethod.Get, $"/playlists/{Guid.NewGuid()}", null, user);
        var collection = await SendAsync(host, HttpMethod.Get, $"/collections/{Guid.NewGuid()}", null, user, "de");
        var english = await SendAsync(host, HttpMethod.Get, $"/collections/{Guid.NewGuid()}", null, await UserAsync(host, null), "en");

        Assert.Equal((HttpStatusCode.NotFound, "playlist.not_found", "Diese Playlist gibt es nicht mehr. Lade die Seite neu."),
            (playlist.Status, playlist.Code, playlist.Detail));
        Assert.Equal((HttpStatusCode.NotFound, "collection.not_found", "Diese Kollektion gibt es nicht mehr. Lade die Seite neu."),
            (collection.Status, collection.Code, collection.Detail));
        Assert.Equal("This collection no longer exists. Reload the page.", english.Detail);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task SaveOwnItemReview_answers_errors_at_the_text_field_without_the_text(DatabaseKind kind)
    {
        await using var host = await ItemHost.StartAsync(kind, postgres);
        var user = await UserAsync(host, "de");

        var problem = await SaveReviewAsync(host, user);

        Assert.Equal(new Dictionary<string, string> { ["text"] = ReviewLengthDe }, problem.Errors);
        Assert.DoesNotContain(LongReview, problem.Detail, StringComparison.Ordinal);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task SetItemState_answers_errors_at_the_rating_field(DatabaseKind kind)
    {
        await using var host = await ItemHost.StartAsync(kind, postgres);
        var user = await UserAsync(host, "en");

        var outOfRange = await SendAsync(host, HttpMethod.Put, $"/items/{Guid.NewGuid()}/state", new { rating = 101 }, user);
        var both = await SendAsync(host, HttpMethod.Put, $"/items/{Guid.NewGuid()}/state", new { rating = 50, clearRating = true }, user, "de");

        Assert.Equal((HttpStatusCode.BadRequest, "item.state_invalid", "A rating lies between 0 and 100. Choose another rating."),
            (outOfRange.Status, outOfRange.Code, outOfRange.Detail));
        Assert.Equal(new Dictionary<string, string> { ["rating"] = "A rating lies between 0 and 100. Choose another rating." }, outOfRange.Errors);
        Assert.Equal(new Dictionary<string, string> { ["rating"] = "A rating cannot be set and removed at the same time. Choose one of the two." }, both.Errors);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task SendRecommendation_answers_errors_at_every_failing_field_without_the_note(DatabaseKind kind)
    {
        await using var host = await ItemHost.StartAsync(kind, postgres);
        var library = await host.CreateLibraryAsync("Movies", ItemHost.Movies, host.Folder("movies"));
        var heat = await SocialSeed.MovieAsync(host, library.Id, "Heat", "949");
        var sender = await LocaleAsync(host, await BrowseSeed.UserAsync(host, library.Id), "de");
        var reader = await BrowseSeed.UserAsync(host, library.Id);
        var note = new string('n', 501);

        var both = await SendAsync(host, HttpMethod.Post, "/recommendations", new { itemId = heat.Id, userIds = Array.Empty<Guid>(), note }, sender);
        var recipients = await SendAsync(host, HttpMethod.Post, "/recommendations", new { itemId = heat.Id, userIds = Array.Empty<Guid>() },
            await LocaleAsync(host, sender, null), "en");
        var noteOnly = await SendAsync(host, HttpMethod.Post, "/recommendations", new { itemId = heat.Id, userIds = new[] { reader }, note }, sender, "de");

        Assert.Equal((HttpStatusCode.BadRequest, "recommendation.note_invalid", "Eine Notiz hat höchstens 500 Zeichen. Kürz sie."), (both.Status, both.Code, both.Detail));
        Assert.Equal(new Dictionary<string, string>
        {
            ["userIds"] = "Wähl 1 bis 50 Personen.",
            ["note"] = "Eine Notiz hat höchstens 500 Zeichen. Kürz sie.",
        }, both.Errors);
        Assert.Equal((HttpStatusCode.BadRequest, "recommendation.targets_invalid", "Choose 1 to 50 people."), (recipients.Status, recipients.Code, recipients.Detail));
        Assert.Equal(new Dictionary<string, string> { ["userIds"] = "Choose 1 to 50 people." }, recipients.Errors);
        Assert.Equal(new Dictionary<string, string> { ["note"] = "Eine Notiz hat höchstens 500 Zeichen. Kürz sie." }, noteOnly.Errors);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task SetOwnNotificationPrefs_answers_errors_at_the_off_field(DatabaseKind kind)
    {
        await using var host = await ItemHost.StartAsync(kind, postgres);
        var user = await UserAsync(host, null);

        var unknown = await SendAsync(host, HttpMethod.Put, "/users/me/notification-prefs", new { off = new[] { "nope" } }, user, "en");
        var twice = await SendAsync(host, HttpMethod.Put, "/users/me/notification-prefs", new { off = new[] { "recommendation", "recommendation" } }, user, "de");
        var missing = await SendAsync(host, HttpMethod.Put, "/users/me/notification-prefs", new { }, user, "en");

        Assert.Equal((HttpStatusCode.BadRequest, "request.invalid", "The server does not know one of these notification kinds. Reload the page and choose again."),
            (unknown.Status, unknown.Code, unknown.Detail));
        Assert.Equal(new Dictionary<string, string> { ["off"] = "The server does not know one of these notification kinds. Reload the page and choose again." },
            unknown.Errors);
        Assert.Equal(new Dictionary<string, string> { ["off"] = "Eine Benachrichtigungsart steht doppelt in der Liste. Lade die Seite neu und wähl noch einmal." },
            twice.Errors);
        Assert.Equal(new Dictionary<string, string> { ["off"] = "The list of switched-off notifications is missing. Reload the page and try again." }, missing.Errors);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task The_notification_page_size_names_its_limit(DatabaseKind kind)
    {
        await using var host = await ItemHost.StartAsync(kind, postgres);
        var user = await UserAsync(host, "de");

        var problem = await SendAsync(host, HttpMethod.Get, "/notifications?limit=101", null, user);

        Assert.Equal((HttpStatusCode.BadRequest, "request.invalid", "Eine Seite fasst 1 bis 100 Benachrichtigungen. Frag weniger an."),
            (problem.Status, problem.Code, problem.Detail));
    }

    private const string CollectionNameDe = "Ein Kollektionsname hat 1 bis 300 Zeichen. Gib einen Namen ein oder kürz ihn.";
    private const string CollectionNameEn = "A collection name has 1 to 300 characters. Enter a name or shorten it.";
    private const string PlaylistNameDe = "Ein Playlist-Name hat 1 bis 100 Zeichen. Gib einen Namen ein oder kürz ihn.";
    private const string PlaylistNameEn = "A playlist name has 1 to 100 characters. Enter a name or shorten it.";

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task CreateCollection_answers_errors_at_the_name_field(DatabaseKind kind)
    {
        await using var host = await ItemHost.StartAsync(kind, postgres);
        var german = await UserAsync(host, "de");
        var unset = await UserAsync(host, null);
        var body = new { libraryId = Guid.NewGuid(), kind = "manual", name = "  " };

        var byLocale = await SendAsync(host, HttpMethod.Post, "/collections", body, german);
        var byHeader = await SendAsync(host, HttpMethod.Post, "/collections", body, unset, "en");

        Assert.Equal((HttpStatusCode.BadRequest, "collection.name_invalid", CollectionNameDe), (byLocale.Status, byLocale.Code, byLocale.Detail));
        Assert.Equal(new Dictionary<string, string> { ["name"] = CollectionNameDe }, byLocale.Errors);
        Assert.Equal(new Dictionary<string, string> { ["name"] = CollectionNameEn }, byHeader.Errors);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task UpdateCollection_answers_errors_at_the_name_field(DatabaseKind kind)
    {
        await using var host = await ItemHost.StartAsync(kind, postgres);
        var user = await UserAsync(host, null);

        var german = await SendAsync(host, HttpMethod.Patch, $"/collections/{Guid.NewGuid()}", new { name = new string('c', 301) }, user, "de");
        var english = await SendAsync(host, HttpMethod.Patch, $"/collections/{Guid.NewGuid()}", new { name = "" }, user, "en");

        Assert.Equal((HttpStatusCode.BadRequest, "collection.name_invalid"), (german.Status, german.Code));
        Assert.Equal(new Dictionary<string, string> { ["name"] = CollectionNameDe }, german.Errors);
        Assert.Equal(new Dictionary<string, string> { ["name"] = CollectionNameEn }, english.Errors);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task A_smart_collection_filter_names_the_allowed_years(DatabaseKind kind)
    {
        await using var host = await ItemHost.StartAsync(kind, postgres);
        var user = await UserAsync(host, "en");

        var problem = await SendAsync(host, HttpMethod.Post, "/collections",
            new { libraryId = Guid.NewGuid(), kind = "smart", name = "Old", filter = new { yearFrom = 1700 } }, user);

        Assert.Equal((HttpStatusCode.BadRequest, "collection.filter_invalid", "Years lie between 1800 and 3000. Correct the years."),
            (problem.Status, problem.Code, problem.Detail));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task CreatePlaylist_answers_errors_at_the_name_field(DatabaseKind kind)
    {
        await using var host = await ItemHost.StartAsync(kind, postgres);
        var german = await UserAsync(host, "de");
        var unset = await UserAsync(host, null);

        var byLocale = await SendAsync(host, HttpMethod.Post, "/playlists", new { name = "" }, german);
        var byHeader = await SendAsync(host, HttpMethod.Post, "/playlists", new { name = new string('p', 101) }, unset, "en");

        Assert.Equal((HttpStatusCode.BadRequest, "request.invalid", PlaylistNameDe), (byLocale.Status, byLocale.Code, byLocale.Detail));
        Assert.Equal(new Dictionary<string, string> { ["name"] = PlaylistNameDe }, byLocale.Errors);
        Assert.Equal(new Dictionary<string, string> { ["name"] = PlaylistNameEn }, byHeader.Errors);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task RenamePlaylist_answers_errors_at_the_name_field(DatabaseKind kind)
    {
        await using var host = await ItemHost.StartAsync(kind, postgres);
        var user = await UserAsync(host, null);

        var german = await SendAsync(host, HttpMethod.Put, $"/playlists/{Guid.NewGuid()}", new { name = " ", version = 1 }, user, "de");
        var english = await SendAsync(host, HttpMethod.Put, $"/playlists/{Guid.NewGuid()}", new { name = new string('p', 101), version = 1 }, user, "en");

        Assert.Equal((HttpStatusCode.BadRequest, "request.invalid", PlaylistNameDe), (german.Status, german.Code, german.Detail));
        Assert.Equal(new Dictionary<string, string> { ["name"] = PlaylistNameDe }, german.Errors);
        Assert.Equal(new Dictionary<string, string> { ["name"] = PlaylistNameEn }, english.Errors);
    }
}
