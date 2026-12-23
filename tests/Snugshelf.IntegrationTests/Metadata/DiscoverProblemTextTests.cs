using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Snugshelf.Core.Data;
using Snugshelf.IntegrationTests.Database;
using Snugshelf.IntegrationTests.Postgres;
using Snugshelf.Server.Tests;

namespace Snugshelf.IntegrationTests.Metadata;

/// <summary>
/// Server-localized <c>detail</c> of the Discover, person, search, surprise and history problems (VIEWS.md 9.3, D173): a site
/// key with an argument and a default text in German and English by <c>User.Locale</c> (which wins over
/// <c>Accept-Language</c>) and by <c>Accept-Language</c>; the English <c>title</c> stays. SQLite only: the texts do not
/// depend on the provider.
/// </summary>
public sealed class DiscoverProblemTextTests(PostgresFixture postgres)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private sealed record Problem(HttpStatusCode Status, string Code, string Title, string? Detail, bool HasErrors);

    private const string SearchDe = "Eine Suche braucht 2 bis 100 Zeichen. Ändere die Suche.";
    private const string SearchEn = "A search needs 2 to 100 characters. Change the search.";
    private const string PersonDe = "Diese Person gibt es nicht. Lade die Seite neu.";
    private const string PersonEn = "This person does not exist. Reload the page.";

    private static async Task<Problem> SendAsync(ItemHost host, HttpMethod method, string url, string language, object? body = null)
    {
        using var request = new HttpRequestMessage(method, "/api/v1" + url) { Content = body is null ? null : JsonContent.Create(body) };
        request.Headers.Authorization = TestAuth.Admin(host.AdminId);
        request.Headers.AcceptLanguage.ParseAdd(language);
        using var response = await host.Client.SendAsync(request, Ct);
        var root = JsonDocument.Parse(await response.Content.ReadAsStringAsync(Ct)).RootElement;
        return new Problem(response.StatusCode, root.GetProperty("code").GetString()!, root.GetProperty("title").GetString()!,
            root.TryGetProperty("detail", out var detail) ? detail.GetString() : null, root.TryGetProperty("errors", out _));
    }

    private static async Task SetLocaleAsync(ItemHost host, string? locale)
    {
        await using var db = await host.ContextAsync();
        await db.Users.Where(u => u.Id == host.AdminId).ExecuteUpdateAsync(s => s.SetProperty(u => u.Locale, locale), Ct);
    }

    [Fact]
    public async Task The_search_length_names_its_limits_in_the_user_locale_before_the_header()
    {
        await using var host = await ItemHost.StartAsync(DatabaseKind.Sqlite, postgres);
        const string Url = "/search?q=a";

        await SetLocaleAsync(host, "de");
        var byLocale = await SendAsync(host, HttpMethod.Get, Url, "en");
        await SetLocaleAsync(host, "en");
        var localeBeatsHeader = await SendAsync(host, HttpMethod.Get, Url, "de");
        await SetLocaleAsync(host, null);
        var headerGerman = await SendAsync(host, HttpMethod.Get, Url, "de-DE,en;q=0.5");
        var headerEnglish = await SendAsync(host, HttpMethod.Get, Url, "en");

        Assert.Equal(new Problem(HttpStatusCode.BadRequest, "search.query_invalid", "The search term must be 2 to 100 characters long.", SearchDe, false), byLocale);
        Assert.Equal(SearchEn, localeBeatsHeader.Detail);
        Assert.Equal(SearchDe, headerGerman.Detail);
        Assert.Equal(SearchEn, headerEnglish.Detail);
    }

    [Fact]
    public async Task An_unknown_person_answers_the_default_text_in_the_user_locale_before_the_header()
    {
        await using var host = await ItemHost.StartAsync(DatabaseKind.Sqlite, postgres);
        var url = $"/people/{Guid.CreateVersion7()}";

        await SetLocaleAsync(host, "de");
        var byLocale = await SendAsync(host, HttpMethod.Get, url, "en");
        await SetLocaleAsync(host, "en");
        var localeBeatsHeader = await SendAsync(host, HttpMethod.Get, url, "de");
        await SetLocaleAsync(host, null);
        var headerGerman = await SendAsync(host, HttpMethod.Get, url, "de");
        var headerEnglish = await SendAsync(host, HttpMethod.Get, url, "en");

        Assert.Equal(new Problem(HttpStatusCode.NotFound, "person.not_found", "Person not found.", PersonDe, false), byLocale);
        Assert.Equal(PersonEn, localeBeatsHeader.Detail);
        Assert.Equal(PersonDe, headerGerman.Detail);
        Assert.Equal(PersonEn, headerEnglish.Detail);
    }

    [Fact]
    public async Task Surprise_filters_out_of_range_name_the_allowed_values()
    {
        await using var host = await ItemHost.StartAsync(DatabaseKind.Sqlite, postgres);

        var age = await SendAsync(host, HttpMethod.Get, "/surprise?maxAgeRating=5", "de");
        var runtime = await SendAsync(host, HttpMethod.Get, "/surprise?maxRuntime=0", "en");
        var rating = await SendAsync(host, HttpMethod.Get, "/surprise?minRating=11", "de");

        Assert.Equal(new Problem(HttpStatusCode.BadRequest, "item.field_invalid", "maxAgeRating must be one of 0, 6, 12, 16, 18.",
            "Diese Altersfreigabe gibt es nicht. Erlaubt sind 0, 6, 12, 16, 18. Wähl eine davon.", false), age);
        Assert.Equal(("maxRuntime must be 1 to 1440 minutes.", "The length lies between 1 and 1440 minutes. Choose a length in this range."),
            (runtime.Title, runtime.Detail));
        Assert.Equal("Die Mindestbewertung liegt zwischen 0 und 10. Wähl einen Wert in diesem Bereich.", rating.Detail);
    }

    [Fact]
    public async Task Discover_requests_the_server_cannot_read_answer_their_site_texts()
    {
        await using var host = await ItemHost.StartAsync(DatabaseKind.Sqlite, postgres);

        var title = await SendAsync(host, HttpMethod.Get, "/discover/episode/tmdb:1399", "de");
        var details = await SendAsync(host, HttpMethod.Get, "/discover/show/tmdb:0/details", "en");
        var listRequired = await SendAsync(host, HttpMethod.Get, "/discover?provider=tmdb", "en");
        var listUnknown = await SendAsync(host, HttpMethod.Get, "/discover?category=books", "de");
        var history = await SendAsync(host, HttpMethod.Get, "/users/me/history?origin=radio", "en");

        Assert.Equal(new Problem(HttpStatusCode.BadRequest, "discover.id_invalid", "kind is movie or show, catalogueId <provider>:<key> with a key its provider accepts.",
            "Öffnen lassen sich nur Filme und Serien mit einem gültigen Katalogtitel. Lade die Seite neu.", false), title);
        Assert.Equal("Only movies and shows with a valid catalogue title can be opened. Reload the page.", details.Detail);
        Assert.Equal((HttpStatusCode.BadRequest, "request.invalid", "The app did not say which list to show. Update the app."),
            (listRequired.Status, listRequired.Code, listRequired.Detail));
        Assert.Equal((HttpStatusCode.BadRequest, "request.invalid", "Die App hat nach einer Liste gefragt, die der Server nicht kennt. Aktualisiere die App."),
            (listUnknown.Status, listUnknown.Code, listUnknown.Detail));
        Assert.Equal((HttpStatusCode.BadRequest, "request.invalid", "The app asked for the history in a way the server does not know. Update the app."),
            (history.Status, history.Code, history.Detail));
    }

    [Fact]
    public async Task Without_an_active_catalogue_the_catalogue_operations_say_so()
    {
        await using var host = await ItemHost.StartAsync(DatabaseKind.Sqlite, postgres);

        var list = await SendAsync(host, HttpMethod.Get, "/discover?category=movies&list=trending", "de");
        var wish = await SendAsync(host, HttpMethod.Put, "/discover/watchlist", "en", new { kind = "movie", catalogueId = "tmdb:603" });

        Assert.Equal(new Problem(HttpStatusCode.Conflict, "feature.unavailable", "No catalogue provider is active.",
            "Es ist kein Katalog eingeschaltet, deshalb geht das gerade nicht. Bitte einen Admin, einen Katalog einzuschalten.", false), list);
        Assert.Equal((HttpStatusCode.Conflict, "No catalogue is switched on, so this is not available. Ask an admin to switch on a catalogue."),
            (wish.Status, wish.Detail));
    }

    [Fact]
    public async Task Unknown_titles_and_lists_and_an_unreachable_catalogue_answer_their_texts()
    {
        var web = new FakeWeb();
        await using var host = await ItemHost.StartAsync(DatabaseKind.Sqlite, postgres, s => FakeProviders.Use(s, web));

        var title = await SendAsync(host, HttpMethod.Put, "/discover/watchlist", "de", new { kind = "movie", catalogueId = "tmdb:1399" });
        var list = await SendAsync(host, HttpMethod.Get, "/discover?provider=tmdb&list=everything", "en");
        var unserved = await SendAsync(host, HttpMethod.Get, "/discover/movie/nosuch:1", "de");
        web.Down = true;
        var down = await SendAsync(host, HttpMethod.Get, "/discover?category=anime", "en");

        Assert.Equal(new Problem(HttpStatusCode.NotFound, "discover.not_found", "The catalogue does not know this title.",
            "Der Katalog kennt diesen Titel nicht. Wähl einen anderen Titel.", false), title);
        Assert.Equal((HttpStatusCode.NotFound, "discover.not_found", "No active catalogue offers this list. Reload the page."), (list.Status, list.Code, list.Detail));
        Assert.Equal((HttpStatusCode.NotFound, "discover.not_found", "Kein aktiver Katalog bietet diesen Titel an. Bitte einen Admin, seinen Katalog einzuschalten."),
            (unserved.Status, unserved.Code, unserved.Detail));
        Assert.Equal((HttpStatusCode.ServiceUnavailable, "metadata.provider_unavailable", "The catalogue cannot be reached right now. Try again later."),
            (down.Status, down.Code, down.Detail));
    }
}
