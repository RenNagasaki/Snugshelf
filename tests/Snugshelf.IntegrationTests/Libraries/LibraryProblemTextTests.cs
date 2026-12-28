using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Snugshelf.Core.Data;
using Snugshelf.Core.Libraries;
using Snugshelf.IntegrationTests.Database;
using Snugshelf.IntegrationTests.Metadata;
using Snugshelf.IntegrationTests.Postgres;
using Snugshelf.LibraryTypes.Video;
using Snugshelf.Server.Libraries;
using Snugshelf.Server.Tests;

namespace Snugshelf.IntegrationTests.Libraries;

/// <summary>
/// Server-localized <c>detail</c> of the library, scan, job and clip problems (VIEWS.md 9.3, D173): a site key with an
/// argument and a default text, in German and English by <c>User.Locale</c> (which wins over <c>Accept-Language</c>)
/// and by <c>Accept-Language</c>; the English <c>title</c> stays. SQLite only: the texts do not depend on the provider.
/// </summary>
public sealed class LibraryProblemTextTests(PostgresFixture postgres)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private sealed record Problem(HttpStatusCode Status, string Code, string Title, string? Detail);

    private static async Task<Problem> SendAsync(ItemHost host, HttpMethod method, string url, string language, object? body = null)
    {
        var request = new HttpRequestMessage(method, "/api/v1" + url) { Content = body is null ? null : JsonContent.Create(body) };
        request.Headers.Authorization = TestAuth.Admin(host.AdminId);
        request.Headers.AcceptLanguage.ParseAdd(language);
        var response = await host.Client.SendAsync(request, Ct);
        var root = JsonDocument.Parse(await response.Content.ReadAsStringAsync(Ct)).RootElement;
        return new Problem(response.StatusCode, root.GetProperty("code").GetString()!, root.GetProperty("title").GetString()!,
            root.TryGetProperty("detail", out var detail) ? detail.GetString() : null);
    }

    private static async Task SetLocaleAsync(ItemHost host, string? locale)
    {
        await using var db = await host.ContextAsync();
        await db.Users.Where(u => u.Id == host.AdminId).ExecuteUpdateAsync(s => s.SetProperty(u => u.Locale, locale), Ct);
    }

    private static object LongName(ItemHost host) =>
        new { name = new string('n', 201), type = VideoTypeNames.Movies, folders = new[] { host.Folder("movies") } };

    [Fact]
    public async Task A_site_key_with_an_argument_follows_the_user_locale_before_the_header()
    {
        await using var host = await ItemHost.StartAsync(DatabaseKind.Sqlite, postgres);

        await SetLocaleAsync(host, "de");
        var german = await SendAsync(host, HttpMethod.Post, "/libraries", "en", LongName(host));
        await SetLocaleAsync(host, "en");
        var english = await SendAsync(host, HttpMethod.Post, "/libraries", "de", LongName(host));

        Assert.Equal(new Problem(HttpStatusCode.BadRequest, LibraryService.NameInvalidCode, "The name needs 1 to 200 characters.",
            "Der Name der Bibliothek braucht 1 bis 200 Zeichen. Gib einen passenden Namen ein."), german);
        Assert.Equal("The library name needs 1 to 200 characters. Enter a fitting name.", english.Detail);
    }

    [Fact]
    public async Task A_site_key_with_an_argument_follows_the_header_without_a_user_locale()
    {
        await using var host = await ItemHost.StartAsync(DatabaseKind.Sqlite, postgres);
        var library = await host.CreateLibraryAsync("Filme", VideoTypeNames.Movies, host.Folder("movies"));
        var body = new { folders = new[] { "/elsewhere/films" } };

        var german = await SendAsync(host, HttpMethod.Post, $"/libraries/{library.Id}/scan", "de-DE,en;q=0.5", body);
        var english = await SendAsync(host, HttpMethod.Post, $"/libraries/{library.Id}/scan", "en-GB", body);

        Assert.Equal((HttpStatusCode.BadRequest, "scan.folder_outside_library", "„/elsewhere/films“ liegt in keinem Ordner dieser Bibliothek. Wähl einen Ordner innerhalb der Bibliothek."),
            (german.Status, german.Code, german.Detail));
        Assert.Equal("“/elsewhere/films” is not inside a folder of this library. Choose a folder within the library.", english.Detail);
    }

    [Fact]
    public async Task A_default_text_follows_the_user_locale_and_the_header()
    {
        await using var host = await ItemHost.StartAsync(DatabaseKind.Sqlite, postgres);
        var url = $"/jobs/{Guid.CreateVersion7()}";

        var byHeaderGerman = await SendAsync(host, HttpMethod.Get, url, "de");
        var byHeaderEnglish = await SendAsync(host, HttpMethod.Get, url, "en");
        await SetLocaleAsync(host, "de");
        var byLocaleGerman = await SendAsync(host, HttpMethod.Get, url, "en");

        Assert.Equal(new Problem(HttpStatusCode.NotFound, "jobs.not_found", "Job not found.", "Diese Aufgabe gibt es nicht. Lade die Seite neu."), byHeaderGerman);
        Assert.Equal("This job does not exist. Reload the page.", byHeaderEnglish.Detail);
        Assert.Equal("Diese Aufgabe gibt es nicht. Lade die Seite neu.", byLocaleGerman.Detail);
    }

    [Fact]
    public async Task The_library_and_job_admin_sites_name_the_folder_and_the_job_kind()
    {
        await using var host = await ItemHost.StartAsync(DatabaseKind.Sqlite, postgres);
        var library = await host.CreateLibraryAsync("Filme", VideoTypeNames.Movies, host.Folder("movies"));

        var missing = await SendAsync(host, HttpMethod.Put, $"/libraries/{Guid.CreateVersion7()}", "de",
            new { name = "Filme", folders = new[] { host.Folder("movies") } });
        var relative = await SendAsync(host, HttpMethod.Post, "/libraries", "en",
            new { name = "Relative", type = VideoTypeNames.Movies, folders = new[] { "media/films" } });
        var kind = await SendAsync(host, HttpMethod.Post, "/jobs", "de", new { kind = "library-delete" });
        var noLibrary = await SendAsync(host, HttpMethod.Post, "/jobs", "en", new { kind = "backup", libraryId = library.Id });

        Assert.Equal((HttpStatusCode.NotFound, "Diese Bibliothek gibt es nicht. Lade die Seite neu."), (missing.Status, missing.Detail));
        Assert.Equal((HttpStatusCode.BadRequest, "“media/films” is not an absolute path. Enter the full path."), (relative.Status, relative.Detail));
        Assert.Equal((HttpStatusCode.BadRequest, "Die Aufgabe „library-delete“ lässt sich nicht von Hand starten. Wähl eine andere Aufgabe."), (kind.Status, kind.Detail));
        Assert.Equal((HttpStatusCode.BadRequest, "request.invalid", "The job “backup” does not run for a single library. Start it without a library."),
            (noLibrary.Status, noLibrary.Code, noLibrary.Detail));
    }

    [Fact]
    public async Task Overlapping_folders_name_both_folders()
    {
        await using var host = await ItemHost.StartAsync(DatabaseKind.Sqlite, postgres);
        var movies = host.Folder("movies");
        await host.CreateLibraryAsync("Filme", VideoTypeNames.Movies, movies);
        var shows = host.Folder("shows");

        var inRequest = await SendAsync(host, HttpMethod.Post, "/libraries", "de",
            new { name = "Serien", type = VideoTypeNames.Shows, folders = new[] { shows, shows } });
        var otherLibrary = await SendAsync(host, HttpMethod.Post, "/libraries", "en",
            new { name = "Mehr Filme", type = VideoTypeNames.Movies, folders = new[] { movies } });

        Assert.Equal((HttpStatusCode.Conflict, LibraryService.FolderOverlapCode,
            $"Die Ordner „{shows}“ und „{shows}“ überschneiden sich. Ein Bibliotheksordner darf nicht in einem anderen liegen."),
            (inRequest.Status, inRequest.Code, inRequest.Detail));
        Assert.Equal((HttpStatusCode.Conflict, LibraryService.FolderOverlapCode,
            $"The folder “{movies}” overlaps “{movies}” of another library. Choose another folder."),
            (otherLibrary.Status, otherLibrary.Code, otherLibrary.Detail));
    }

    [Fact]
    public async Task The_admin_content_page_size_names_its_limit()
    {
        await using var host = await ItemHost.StartAsync(DatabaseKind.Sqlite, postgres);

        var german = await SendAsync(host, HttpMethod.Get, "/admin/content?pageSize=201", "de");
        var english = await SendAsync(host, HttpMethod.Get, "/admin/content?pageSize=0", "en");

        Assert.Equal((HttpStatusCode.BadRequest, "item.field_invalid", "Die Seitengröße liegt zwischen 1 und 200. Wähl eine Seitengröße in diesem Bereich."),
            (german.Status, german.Code, german.Detail));
        Assert.Equal("The page size lies between 1 and 200. Choose a page size in this range.", english.Detail);
    }

    [Fact]
    public async Task A_clip_request_problem_names_its_limit()
    {
        await using var host = await ItemHost.StartAsync(DatabaseKind.Sqlite, postgres);

        var german = await SendAsync(host, HttpMethod.Get, "/clips?limit=0", "de");
        var english = await SendAsync(host, HttpMethod.Get, "/clips?limit=0", "en");

        Assert.Equal(new Problem(HttpStatusCode.BadRequest, "request.invalid", "limit must be 1 to 200.", "Die Seitengröße liegt zwischen 1 und 200. Aktualisiere die App."), german);
        Assert.Equal("The page size lies between 1 and 200. Update the app.", english.Detail);
    }
}
