using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Snugshelf.Core.Data;
using Snugshelf.Core.Entities;
using Snugshelf.Core.Metadata;
using Snugshelf.IntegrationTests.Database;
using Snugshelf.IntegrationTests.Metadata;
using Snugshelf.IntegrationTests.Postgres;
using Snugshelf.LibraryTypes.Video;
using Snugshelf.Server.Tests;

namespace Snugshelf.IntegrationTests.Items;

/// <summary>
/// Server-localized <c>detail</c> and <c>errors</c> of the item, image, theme and purge problems (VIEWS.md 4.5, 9.3, D173):
/// a site key with an argument and a default text, in German and English by <c>User.Locale</c> (which wins over
/// <c>Accept-Language</c>) and by <c>Accept-Language</c>; the English <c>title</c> stays. SQLite only: the texts do not
/// depend on the provider.
/// </summary>
public sealed class ItemProblemTextTests(PostgresFixture postgres)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private sealed record Problem(HttpStatusCode Status, string Code, string Title, string? Detail, IReadOnlyDictionary<string, string>? Errors);

    private static async Task<Problem> SendAsync(ItemHost host, HttpMethod method, string url, string language, object? body = null, bool signedIn = true)
    {
        var request = new HttpRequestMessage(method, "/api/v1" + url) { Content = body is null ? null : JsonContent.Create(body) };
        if (signedIn)
            request.Headers.Authorization = TestAuth.Admin(host.AdminId);
        request.Headers.AcceptLanguage.ParseAdd(language);
        var response = await host.Client.SendAsync(request, Ct);
        var root = JsonDocument.Parse(await response.Content.ReadAsStringAsync(Ct)).RootElement;
        Dictionary<string, string>? errors = null;
        if (root.TryGetProperty("errors", out var list))
            errors = list.EnumerateObject().ToDictionary(p => p.Name, p => p.Value.GetString()!, StringComparer.Ordinal);
        return new Problem(response.StatusCode, root.GetProperty("code").GetString()!, root.GetProperty("title").GetString()!,
            root.TryGetProperty("detail", out var detail) ? detail.GetString() : null, errors);
    }

    private static async Task SetLocaleAsync(ItemHost host, string? locale)
    {
        await using var db = await host.ContextAsync();
        await db.Users.Where(u => u.Id == host.AdminId).ExecuteUpdateAsync(s => s.SetProperty(u => u.Locale, locale), Ct);
    }

    private static async Task<Item> MovieAsync(ItemHost host, DateTimeOffset? removedAt = null)
    {
        var library = await host.CreateLibraryAsync("Filme", ItemHost.Movies, host.Folder("movies"));
        return await host.AddItemAsync(library.Id, VideoKinds.Movie, "Alien", removedAt: removedAt);
    }

    [Fact]
    public async Task The_item_editor_names_every_invalid_field_in_the_user_locale_before_the_header()
    {
        await using var host = await ItemHost.StartAsync(DatabaseKind.Sqlite, postgres);
        var movie = await MovieAsync(host);
        var body = new { title = new string('t', 501), year = 1700 };

        await SetLocaleAsync(host, "de");
        var german = await SendAsync(host, HttpMethod.Patch, $"/items/{movie.Id}", "en", body);
        await SetLocaleAsync(host, "en");
        var english = await SendAsync(host, HttpMethod.Patch, $"/items/{movie.Id}", "de", body);

        Assert.Equal((HttpStatusCode.BadRequest, ItemErrors.FieldInvalid, "The title needs 1 to 500 characters.",
            "Der Titel braucht 1 bis 500 Zeichen. Gib einen passenden Titel ein."), (german.Status, german.Code, german.Title, german.Detail));
        Assert.Equal(new Dictionary<string, string>
        {
            ["title"] = "Der Titel braucht 1 bis 500 Zeichen. Gib einen passenden Titel ein.",
            ["year"] = "Das Jahr liegt zwischen 1800 und 2200. Gib ein Jahr in diesem Bereich ein.",
        }, german.Errors);
        Assert.Equal("The title needs 1 to 500 characters. Enter a fitting title.", english.Detail);
        Assert.Equal(new Dictionary<string, string>
        {
            ["title"] = "The title needs 1 to 500 characters. Enter a fitting title.",
            ["year"] = "The year lies between 1800 and 2200. Enter a year in this range.",
        }, english.Errors);
    }

    [Fact]
    public async Task A_refused_episode_ordering_answers_errors_for_the_episode_ordering_property()
    {
        await using var host = await ItemHost.StartAsync(DatabaseKind.Sqlite, postgres);
        var movie = await MovieAsync(host);
        var body = new { episodeOrdering = "tmdb.aired" };

        var german = await SendAsync(host, HttpMethod.Patch, $"/items/{movie.Id}", "de", body);
        var english = await SendAsync(host, HttpMethod.Patch, $"/items/{movie.Id}", "en", body);

        Assert.Equal((HttpStatusCode.BadRequest, ItemErrors.SettingInvalid, "EpisodeOrdering is a setting of shows."), (german.Status, german.Code, german.Title));
        Assert.Equal(new Dictionary<string, string> { ["episodeOrdering"] = "Die Episodenordnung ist eine Einstellung von Serien. Entferne sie hier." },
            german.Errors);
        Assert.Equal(new Dictionary<string, string> { ["episodeOrdering"] = "The episode ordering is a setting of shows. Remove it here." },
            english.Errors);
        Assert.Equal("The episode ordering is a setting of shows. Remove it here.", english.Detail);
    }

    [Fact]
    public async Task A_site_key_with_an_argument_follows_the_header_without_a_user_locale()
    {
        await using var host = await ItemHost.StartAsync(DatabaseKind.Sqlite, postgres);

        var german = await SendAsync(host, HttpMethod.Get, "/items?kind=bogus", "de-DE,en;q=0.5");
        var english = await SendAsync(host, HttpMethod.Get, "/items?resolution=8k", "en-GB");

        Assert.Equal(new Problem(HttpStatusCode.BadRequest, ItemErrors.FieldInvalid, "Unknown kind 'bogus'.",
            "Die Art „bogus“ gibt es nicht. Aktualisiere die App.", null), german);
        Assert.Equal((HttpStatusCode.BadRequest, ItemErrors.FieldInvalid, "The resolution “8k” does not exist. Choose one of: sd, hd, uhd."),
            (english.Status, english.Code, english.Detail));
    }

    [Fact]
    public async Task A_default_text_follows_the_user_locale_and_the_header()
    {
        await using var host = await ItemHost.StartAsync(DatabaseKind.Sqlite, postgres);
        var url = $"/items/{Guid.CreateVersion7()}/children";

        var byHeaderGerman = await SendAsync(host, HttpMethod.Get, url, "de");
        var byHeaderEnglish = await SendAsync(host, HttpMethod.Get, url, "en");
        await SetLocaleAsync(host, "de");
        var byLocaleGerman = await SendAsync(host, HttpMethod.Get, url, "en");

        Assert.Equal(new Problem(HttpStatusCode.NotFound, ItemErrors.NotFound, "Item not found.", "Diesen Titel gibt es nicht. Lade die Seite neu.", null),
            byHeaderGerman);
        Assert.Equal("This title does not exist. Reload the page.", byHeaderEnglish.Detail);
        Assert.Equal("Diesen Titel gibt es nicht. Lade die Seite neu.", byLocaleGerman.Detail);
    }

    [Fact]
    public async Task Image_results_answer_their_default_and_site_texts()
    {
        await using var host = await ItemHost.StartAsync(DatabaseKind.Sqlite, postgres);

        var token = await SendAsync(host, HttpMethod.Get, $"/images/{Guid.CreateVersion7()}?st=broken", "de", signedIn: false);
        var width = await SendAsync(host, HttpMethod.Get, $"/images/{Guid.CreateVersion7()}?w=0&st=broken", "en", signedIn: false);
        var provider = await SendAsync(host, HttpMethod.Get, "/images/provider/nosuch/abc?st=broken", "de", signedIn: false);
        var size = await SendAsync(host, HttpMethod.Get, "/images/tmdb/abc.jpg?size=w9&st=broken", "en", signedIn: false);

        Assert.Equal(new Problem(HttpStatusCode.Unauthorized, "media.token_invalid", "Missing or invalid image token.",
            "Der Link ist ungültig. Lade die Seite neu.", null), token);
        Assert.Equal((HttpStatusCode.BadRequest, "image.width_invalid",
            "This image width does not exist. Allowed are 160, 320, 640, 1280 and 1920. Update the app."), (width.Status, width.Code, width.Detail));
        Assert.Equal((HttpStatusCode.NotFound, "image.not_found", "Der Anbieter „nosuch“ liefert keine Bilder. Lade die Seite neu."),
            (provider.Status, provider.Code, provider.Detail));
        Assert.Equal((HttpStatusCode.BadRequest, "image.path_invalid", "This image size does not exist. Allowed are w185, w300, w780, w1280. Update the app."),
            (size.Status, size.Code, size.Detail));
    }

    [Fact]
    public async Task Purge_refusals_and_play_target_answer_their_texts()
    {
        await using var host = await ItemHost.StartAsync(DatabaseKind.Sqlite, postgres);
        var movie = await MovieAsync(host);

        var required = await SendAsync(host, HttpMethod.Delete, $"/items/{movie.Id}", "de");
        var notRemoved = await SendAsync(host, HttpMethod.Delete, $"/items/{movie.Id}?purge=true", "en");
        var missing = await SendAsync(host, HttpMethod.Delete, $"/items/{Guid.CreateVersion7()}?purge=true", "de");
        var nothing = await SendAsync(host, HttpMethod.Get, $"/items/{movie.Id}/play-target", "de");
        await using (var db = await host.ContextAsync())
            await db.Libraries.Where(l => l.Id == movie.LibraryId).ExecuteUpdateAsync(s => s.SetProperty(l => l.DeletingAt, DateTimeOffset.UtcNow), Ct);
        var deleting = await SendAsync(host, HttpMethod.Post, $"/items/{movie.Id}/refresh", "en");

        Assert.Equal((HttpStatusCode.BadRequest, ItemErrors.PurgeRequired,
            "Ein Titel lässt sich nur endgültig löschen, und nur wenn er entfernt ist. Aktualisiere die App."), (required.Status, required.Code, required.Detail));
        Assert.Equal((HttpStatusCode.Conflict, ItemErrors.NotRemoved,
            "Only removed titles can be deleted for good. Remove the files first and scan the library."), (notRemoved.Status, notRemoved.Code, notRemoved.Detail));
        Assert.Equal((HttpStatusCode.NotFound, ItemErrors.NotFound, "Diesen Titel gibt es nicht. Lade die Seite neu."), (missing.Status, missing.Code, missing.Detail));
        Assert.Equal((HttpStatusCode.Conflict, "item.nothing_to_play", "Hier gibt es noch nichts zum Abspielen. Wähl einen anderen Titel."),
            (nothing.Status, nothing.Code, nothing.Detail));
        Assert.Equal((HttpStatusCode.Conflict, "library.deleting", "The library of this title is being deleted. Cancel the deletion to change the title."),
            (deleting.Status, deleting.Code, deleting.Detail));
    }
}
