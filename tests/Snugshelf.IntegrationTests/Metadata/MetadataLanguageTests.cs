using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Headers;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using SkiaSharp;
using Snugshelf.Core.Data;
using Snugshelf.Core.Entities;
using Snugshelf.Core.Security;
using Snugshelf.Data;
using Snugshelf.IntegrationTests.Database;
using Snugshelf.IntegrationTests.Postgres;
using Snugshelf.LibraryTypes.Video;
using Snugshelf.Metadata.Items;
using Snugshelf.Server.Api;
using Snugshelf.Server.Settings;

namespace Snugshelf.IntegrationTests.Metadata;

/// <summary>
/// Sprache der Metadaten als Server-Einstellung (D120): <c>/server-settings</c> nur für Admins, Reihenfolge Bibliothek vor
/// Server vor <c>en-US</c> im Refresh und bei den Kandidaten, Poster der Kandidaten über Snugshelf mit Bild-Token.
/// </summary>
public sealed class MetadataLanguageTests(PostgresFixture postgres)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Server_settings_start_with_english_and_only_admins_change_them(DatabaseKind kind)
    {
        await using var host = await ItemHost.StartAsync(kind, postgres, s => FakeProviders.Use(s, new FakeWeb()));
        var user = await host.AddUserAsync();

        Assert.Equal("en-US", (await host.ReadAsync<ServerSettingsView>(await host.SendAsync(HttpMethod.Get, "/server-settings"))).MetadataLanguage);
        var saved = await host.ReadAsync<ServerSettingsView>(await host.SendAsync(HttpMethod.Put, "/server-settings", new { metadataLanguage = "de-DE" }));
        Assert.Equal("de-DE", saved.MetadataLanguage);
        Assert.NotNull(saved.UpdatedAt);
        Assert.Equal("de-DE", (await host.ReadAsync<ServerSettingsView>(await host.SendAsync(HttpMethod.Get, "/server-settings"))).MetadataLanguage);

        var invalid = await host.SendAsync(HttpMethod.Put, "/server-settings", new { metadataLanguage = "Deutsch" });
        Assert.Equal(HttpStatusCode.BadRequest, invalid.StatusCode);
        Assert.Equal("request.invalid", await ItemHost.CodeAsync(invalid));
        Assert.Equal(HttpStatusCode.Forbidden, (await host.SendAsync(HttpMethod.Get, "/server-settings", userId: user)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await host.SendAsync(HttpMethod.Put, "/server-settings", new { metadataLanguage = "fr" }, userId: user)).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await host.Client.GetAsync("/api/v1/server-settings", Ct)).StatusCode);
        Assert.Equal("de-DE", (await host.ReadAsync<ServerSettingsView>(await host.SendAsync(HttpMethod.Get, "/server-settings"))).MetadataLanguage);
    }

    [Fact]
    public async Task Refresh_asks_tmdb_in_the_library_language_else_the_server_language()
    {
        var web = new FakeWeb().Json("/3/movie/603", """{"id":603,"title":"The Matrix"}""");
        var languages = new ConcurrentQueue<string>();
        web.OnRequest = request =>
        {
            if (request.RequestUri!.AbsolutePath == "/3/movie/603")
                languages.Enqueue(System.Web.HttpUtility.ParseQueryString(request.RequestUri.Query)["language"]!);
            return Task.CompletedTask;
        };
        await using var host = await ItemHost.StartAsync(DatabaseKind.Sqlite, postgres, s => FakeProviders.Use(s, web));
        var plain = await host.CreateLibraryAsync("Movies", ItemHost.Movies, host.Folder("movies"));
        var french = await host.CreateLibraryAsync("Films", ItemHost.Movies, host.Folder("films"), new { Language = "fr-FR" });
        var inPlain = await MatchedMovieAsync(host, plain.Id);
        var inFrench = await MatchedMovieAsync(host, french.Id);

        await host.RefreshItemAsync(inPlain);
        await host.ReadAsync<ServerSettingsView>(await host.SendAsync(HttpMethod.Put, "/server-settings", new { metadataLanguage = "de-DE" }));
        await host.RefreshItemAsync(inPlain);
        await host.RefreshItemAsync(inFrench);

        Assert.Equal(["en-US", "de-DE", "fr-FR"], languages);
    }

    [Fact]
    public async Task Candidates_search_in_the_server_language_and_carry_a_poster_snugshelf_serves()
    {
        var poster = FakeWeb.Png(185, 278, SKColors.Red);
        var web = new FakeWeb()
            .JsonFor("/3/search/movie", "language=de-DE", """{"results":[{"id":603,"title":"Matrix","original_title":"The Matrix","original_language":"en","poster_path":"/p.jpg"}]}""")
            .JsonFor("/3/search/movie", "language=en-US", """{"results":[{"id":603,"title":"The Matrix","original_title":"The Matrix","original_language":"en"}]}""")
            .Bytes("/t/p/w185/p.jpg", poster);
        await using var host = await ItemHost.StartAsync(DatabaseKind.Sqlite, postgres, s => FakeProviders.Use(s, web));
        var library = await host.CreateLibraryAsync("Movies", ItemHost.Movies, host.Folder("movies"));
        var movie = await host.AddItemAsync(library.Id, VideoKinds.Movie, "Matrix");
        await host.ReadAsync<ServerSettingsView>(await host.SendAsync(HttpMethod.Put, "/server-settings", new { metadataLanguage = "de-DE" }));

        var candidate = Assert.Single(await host.ReadAsync<List<MatchCandidate>>(await host.SendAsync(HttpMethod.Get, $"/items/{movie.Id}/match/candidates")));
        Assert.Equal(("603", "Matrix"), (candidate.Id, candidate.Title));
        Assert.StartsWith("api/v1/images/tmdb/p.jpg?st=", candidate.PosterUrl, StringComparison.Ordinal);

        // Der Browser lädt das Poster ohne Header, nur mit dem Token aus der URL.
        var response = await host.Client.GetAsync("/" + candidate.PosterUrl, Ct);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("image/jpeg", response.Content.Headers.ContentType?.MediaType);
        Assert.Equal(poster, await response.Content.ReadAsByteArrayAsync(Ct));
        Assert.Equal(new CacheControlHeaderValue { Private = true, MaxAge = TimeSpan.FromMinutes(10) }, response.Headers.CacheControl);
    }

    [Fact]
    public async Task Poster_needs_a_token_for_that_path_from_an_admin_and_a_plain_file_name()
    {
        var web = new FakeWeb().Bytes("/t/p/w185/p.jpg", FakeWeb.Png(10, 10, SKColors.Red)).Bytes("/t/p/w185/q.jpg", FakeWeb.Png(10, 10, SKColors.Blue));
        await using var host = await ItemHost.StartAsync(DatabaseKind.Sqlite, postgres, s => FakeProviders.Use(s, web));
        var signer = host.Host.Services.GetRequiredService<IMediaUrlSigner>();
        var user = await host.AddUserAsync();
        var admin = signer.SignProviderImage(host.AdminId, 0, "tmdb:/p.jpg");
        string Url(string name, string token) => $"/api/v1/images/tmdb/{name}?st={Uri.EscapeDataString(token)}";
        async Task<(HttpStatusCode, string?)> GetAsync(string url)
        {
            var response = await host.Client.GetAsync(url, Ct);
            return (response.StatusCode, response.IsSuccessStatusCode ? null : await ItemHost.CodeAsync(response));
        }

        Assert.Equal((HttpStatusCode.OK, (string?)null), await GetAsync(Url("p.jpg", admin)));
        Assert.Equal((HttpStatusCode.Unauthorized, "media.token_invalid"), await GetAsync(Url("q.jpg", admin)));
        Assert.Equal((HttpStatusCode.Unauthorized, "media.token_invalid"), await GetAsync("/api/v1/images/tmdb/p.jpg"));
        Assert.Equal((HttpStatusCode.Unauthorized, "media.token_invalid"), await GetAsync(Url("p.jpg", admin[..^2] + "AA")));
        Assert.Equal((HttpStatusCode.Unauthorized, "media.token_invalid"), await GetAsync(Url("p.jpg", signer.SignProviderImage(user, 0, "tmdb:/p.jpg"))));
        Assert.Equal((HttpStatusCode.BadRequest, "image.path_invalid"), await GetAsync(Url("p.gif", signer.SignProviderImage(host.AdminId, 0, "tmdb:/p.gif"))));
        Assert.Equal((HttpStatusCode.BadRequest, "image.path_invalid"), await GetAsync(Url("..%2Fp.jpg", admin)));

        // Neue Generation (Passwortwechsel, Sperre): alte URLs gelten nicht mehr.
        await using (var context = await host.ContextAsync())
            await context.Users.Where(u => u.Id == host.AdminId).ExecuteUpdateAsync(s => s.SetProperty(u => u.TokenGeneration, 1), Ct);
        Assert.Equal((HttpStatusCode.Unauthorized, "media.token_invalid"), await GetAsync(Url("p.jpg", admin)));
    }

    [Fact]
    public async Task Poster_reports_tmdb_failures_and_asks_tmdb_once_per_file()
    {
        var web = new FakeWeb().Bytes("/t/p/w185/p.jpg", FakeWeb.Png(10, 10, SKColors.Red));
        await using var host = await ItemHost.StartAsync(DatabaseKind.Sqlite, postgres, s => FakeProviders.Use(s, web));
        var signer = host.Host.Services.GetRequiredService<IMediaUrlSigner>();
        string Url(string name) => $"/api/v1/images/tmdb/{name}?st={Uri.EscapeDataString(signer.SignProviderImage(host.AdminId, 0, "tmdb:/" + name))}";

        Assert.Equal(HttpStatusCode.OK, (await host.Client.GetAsync(Url("p.jpg"), Ct)).StatusCode);
        var calls = web.Calls;
        Assert.Equal(HttpStatusCode.OK, (await host.Client.GetAsync(Url("p.jpg"), Ct)).StatusCode);
        Assert.Equal(calls, web.Calls);

        var missing = await host.Client.GetAsync(Url("missing.jpg"), Ct);
        Assert.Equal(HttpStatusCode.BadGateway, missing.StatusCode);
        Assert.Equal("metadata.provider_unavailable", await ItemHost.CodeAsync(missing));
    }

    private static async Task<Guid> MatchedMovieAsync(ItemHost host, Guid libraryId)
    {
        var movie = await host.AddItemAsync(libraryId, VideoKinds.Movie, "Matrix");
        await using var context = await host.ContextAsync();
        context.ExternalIds.Add(new ExternalId { ItemId = movie.Id, Provider = "tmdb", Value = "603" });
        await context.SaveChangesAsync(Ct);
        // Wie nach einem Match (D119), sonst sucht der Refresh vorher neu.
        await context.Items.Where(i => i.Id == movie.Id).ExecuteUpdateAsync(s => s.SetProperty(i => i.MatchQuery, "Matrix|"), Ct);
        return movie.Id;
    }

}
