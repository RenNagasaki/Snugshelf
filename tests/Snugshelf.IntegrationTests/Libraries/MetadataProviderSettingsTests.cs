using System.Net;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Snugshelf.Core.Data;
using Snugshelf.Core.Entities;
using Snugshelf.Core.Jobs;
using Snugshelf.Core.Metadata;
using Snugshelf.IntegrationTests.Addons;
using Snugshelf.IntegrationTests.Database;
using Snugshelf.IntegrationTests.Metadata;
using Snugshelf.IntegrationTests.Postgres;
using Snugshelf.Server.Libraries;
using Snugshelf.Server.Tests;

namespace Snugshelf.IntegrationTests.Libraries;

/// <summary>
/// The library settings of the metadata providers (D169 (4), (8)): <c>GET /metadata-providers</c> and the default lists
/// of <c>GET /library-types</c>, the checks of <c>MetadataProviders</c> and <c>EpisodeOrdering</c>, the jobs a change
/// enqueues, and stored values that stay valid when their provider is gone. Both providers.
/// </summary>
public sealed class MetadataProviderSettingsTests(PostgresFixture postgres)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private async Task<ItemHost> StartAsync(DatabaseKind kind, bool withTmdb = true)
    {
        var db = await TestDatabase.CreateAsync(kind, postgres, Ct);
        await AddonFixtures.InstallAsync(db, AddonFixture.Full);
        await AddonFixtures.InstallAsync(db, AddonFixture.Library);
        return await AddonFixtures.StartAsync(db, s => FakeProviders.Use(s, new FakeWeb(), withTmdb));
    }

    private static async Task<MetadataProviderList> ProvidersAsync(ItemHost host, string language)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, "/api/v1/metadata-providers");
        request.Headers.Authorization = TestAuth.Admin(host.AdminId);
        request.Headers.AcceptLanguage.ParseAdd(language);
        return await host.ReadAsync<MetadataProviderList>(await host.Client.SendAsync(request, Ct));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Metadata_providers_list_label_kinds_identity_keys_search_orderings_sizes_and_activity(DatabaseKind kind)
    {
        await using var host = await StartAsync(kind, withTmdb: false);

        var en = await ProvidersAsync(host, "en");
        var de = await ProvidersAsync(host, "de");

        Assert.Equal(["nfo", "tmdb", "bookdb", "fullmeta", "fullfiles"], en.Providers.Select(p => p.Id));
        var nfo = en.Providers[0];
        Assert.Equal((AddonFixtures.NfoId, "NFO files", false, true), (nfo.AddonId, nfo.Label, nfo.Search, nfo.Active));
        Assert.Equal(["movie", "show", "season", "episode"], nfo.Kinds);
        Assert.Empty(nfo.Orderings);
        Assert.Empty(nfo.ImageSizes);
        var tmdb = en.Providers[1];
        Assert.Equal((AddonFixtures.TmdbId, "TMDB", true, false), (tmdb.AddonId, tmdb.Label, tmdb.Search, tmdb.Active));
        Assert.Equal(["tmdb", "imdb", "tvdb"], tmdb.IdentityKeys);
        Assert.Equal([new MetadataOrderingView("tmdb.aired", "TMDB, aired order")], tmdb.Orderings);
        Assert.Equal(["w185", "w300", "w780", "w1280", "h632"], tmdb.ImageSizes);
        var bookdb = en.Providers[2];
        Assert.Equal((AddonFixture.Library.Id, "BookDB", true, true), (bookdb.AddonId, bookdb.Label, bookdb.Search, bookdb.Active));
        Assert.Equal(["bookdb"], bookdb.IdentityKeys);
        Assert.Equal(["normal"], bookdb.ImageSizes);
        Assert.Equal([new MetadataOrderingView("bookdb.volume", "By volume")], bookdb.Orderings);
        Assert.Equal((AddonFixture.Full.Id, false), (en.Providers[3].AddonId, en.Providers[3].Search));
        Assert.Equal(["movie"], en.Providers[3].Kinds);
        Assert.Equal(("NFO-Dateien", "TMDB, Ausstrahlung", "Nach Band"),
            (de.Providers[0].Label, Assert.Single(de.Providers[1].Orderings).Label, Assert.Single(de.Providers[2].Orderings).Label));
        Assert.DoesNotContain("http", (await (await host.SendAsync(HttpMethod.Get, "/metadata-providers")).Content.ReadAsStringAsync(Ct)), StringComparison.Ordinal);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Library_types_list_their_default_metadata_providers(DatabaseKind kind)
    {
        await using var host = await StartAsync(kind);

        var types = await host.ReadAsync<LibraryTypeList>(await host.SendAsync(HttpMethod.Get, "/library-types"));

        Assert.Equal(
            [("movies", (IReadOnlyList<string>)["nfo", "tmdb"]), ("shows", ["nfo", "tmdb"]), ("clips", []), ("youtube", []), ("books", ["bookdb"]), ("casts", [])],
            types.Types.Select(t => (t.Name, t.DefaultMetadataProviders)));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Provider_lists_and_orderings_are_checked_when_new(DatabaseKind kind)
    {
        await using var host = await StartAsync(kind);
        var folder = host.Folder("books");
        async Task<string> RefusedAsync(object settings) =>
            await ItemHost.CodeAsync(await host.SendAsync(HttpMethod.Post, "/libraries", new { name = "x", type = "books", folders = new[] { folder }, settings }));

        Assert.Equal(ItemErrors.OrderingUnavailable, await RefusedAsync(new { episodeOrdering = "tmdb.aired" }));
        Assert.Equal(LibrarySettingsErrors.SettingsInvalid, await RefusedAsync(new { metadataProviders = new[] { "unknown" } }));
        Assert.Equal(LibrarySettingsErrors.SettingsInvalid, await RefusedAsync(new { metadataProviders = new[] { "bookdb", "bookdb" } }));
        Assert.Equal(LibrarySettingsErrors.SettingsInvalid, await RefusedAsync(new { metadataProviders = new[] { "tmdb" } }));
        Assert.Equal(LibrarySettingsErrors.SettingsInvalid, await RefusedAsync(new { metadataProviders = "bookdb" }));

        var books = await host.CreateLibraryAsync("Books", "books", folder, new { metadataProviders = new[] { "bookdb" }, episodeOrdering = "bookdb.volume" });
        var file = await host.CreateLibraryAsync("File books", "books", host.Folder("file"), new { episodeOrdering = "file" });

        Assert.Equal(("[\"bookdb\"]", "bookdb.volume"), (books.Settings["MetadataProviders"]!.ToJsonString(), books.Settings["EpisodeOrdering"]!.GetValue<string>()));
        Assert.Equal("file", file.Settings["EpisodeOrdering"]!.GetValue<string>());
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task A_list_change_refreshes_and_an_ordering_change_refreshes_then_rematches(DatabaseKind kind)
    {
        await using var host = await StartAsync(kind);
        var folder = host.Folder("shows");
        var library = await host.CreateLibraryAsync("Shows", ItemHost.Shows, folder);
        Task<string?> RefreshParametersAsync(object settings) => RefreshParametersOfAsync(host, library.Id, "Shows", folder, settings);

        Assert.DoesNotContain("\"orderingChanged\":true", await RefreshParametersAsync(new { metadataProviders = new[] { "tmdb" } }), StringComparison.Ordinal);
        Assert.Null(await RefreshParametersAsync(new { metadataProviders = new[] { "tmdb" } }));
        Assert.Contains("\"orderingChanged\":true", await RefreshParametersAsync(new { metadataProviders = new[] { "tmdb" }, episodeOrdering = "file" }), StringComparison.Ordinal);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task A_books_library_sent_in_camel_case_refreshes_on_a_list_change_and_rematches_on_an_ordering_change(DatabaseKind kind)
    {
        await using var host = await StartAsync(kind);
        var folder = host.Folder("books");
        var library = await host.CreateLibraryAsync("Books", "books", folder, new { metadataProviders = Array.Empty<string>() });
        Task<string?> RefreshParametersAsync(object settings) => RefreshParametersOfAsync(host, library.Id, "Books", folder, settings);

        Assert.DoesNotContain("\"orderingChanged\":true", await RefreshParametersAsync(new { metadataProviders = new[] { "bookdb" } }), StringComparison.Ordinal);
        Assert.Null(await RefreshParametersAsync(new { metadataProviders = new[] { "bookdb" } }));
        Assert.Contains("\"orderingChanged\":true", await RefreshParametersAsync(new { metadataProviders = new[] { "bookdb" }, episodeOrdering = "bookdb.volume" }), StringComparison.Ordinal);
        await using var context = await host.ContextAsync();
        Assert.Equal("""{"MetadataProviders":["bookdb"],"EpisodeOrdering":"bookdb.volume"}""",
            await context.Libraries.AsNoTracking().Where(l => l.Id == library.Id).Select(l => l.Settings).SingleAsync(Ct));
    }

    /// <summary>
    /// Sends <paramref name="settings"/> (camelCase keys) with <c>PUT /libraries/{id}</c> and answers the parameters of the
    /// library refresh it enqueued, after that refresh ran; <c>null</c> without one.
    /// </summary>
    private static async Task<string?> RefreshParametersOfAsync(ItemHost host, Guid libraryId, string name, string folder, object settings)
    {
        await IdleAsync(host);
        await using var context = await host.ContextAsync();
        var before = await context.Jobs.AsNoTracking().Select(j => j.Id).ToListAsync(Ct);
        Assert.Equal(HttpStatusCode.OK, (await host.SendAsync(HttpMethod.Put, $"/libraries/{libraryId}", new { name, folders = new[] { folder }, settings })).StatusCode);
        var job = await context.Jobs.AsNoTracking().Where(j => j.Kind == JobKinds.MetadataRefresh && j.TargetId == libraryId && !before.Contains(j.Id))
            .SingleOrDefaultAsync(Ct);
        if (job is not null)
            await host.WaitForJobAsync(job.Id);
        return job?.Parameters;
    }

    /// <summary>Waits until no job waits or runs (the first scan of a new library holds it busy).</summary>
    private static async Task IdleAsync(ItemHost host)
    {
        var deadline = DateTime.UtcNow + ItemHost.Wait;
        while (true)
        {
            await using var context = await host.ContextAsync();
            if (!await context.Jobs.AnyAsync(j => j.State == JobState.Queued || j.State == JobState.Running, Ct))
                return;
            Assert.True(DateTime.UtcNow < deadline, "Jobs still active");
            await Task.Delay(20, Ct);
        }
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Stored_values_of_a_missing_provider_stay_on_a_rename(DatabaseKind kind)
    {
        await using var host = await StartAsync(kind, withTmdb: false);
        var folder = host.Folder("shows");
        var library = await host.CreateLibraryAsync("Shows", ItemHost.Shows, folder);
        const string Stored = """{"MetadataProviders":["gone","tmdb"],"EpisodeOrdering":"tmdb.aired"}""";
        await using (var context = await host.ContextAsync())
            await context.Libraries.Where(l => l.Id == library.Id).ExecuteUpdateAsync(s => s.SetProperty(l => l.Settings, Stored), Ct);
        await IdleAsync(host);

        var renamed = await host.ReadAsync<LibraryView>(await host.SendAsync(HttpMethod.Put, $"/libraries/{library.Id}",
            new { name = "Renamed", folders = new[] { folder }, settings = JsonNode.Parse(Stored) }));

        Assert.Equal(("Renamed", "[\"gone\",\"tmdb\"]", "tmdb.aired"),
            (renamed.Name, renamed.Settings["MetadataProviders"]!.ToJsonString(), renamed.Settings["EpisodeOrdering"]!.GetValue<string>()));
        Assert.Equal(ItemErrors.OrderingUnavailable, await ItemHost.CodeAsync(await host.SendAsync(HttpMethod.Put, $"/libraries/{library.Id}",
            new { name = "Renamed", folders = new[] { folder }, settings = new { metadataProviders = new[] { "gone", "tmdb" }, episodeOrdering = "tmdb.dvd" } })));
    }
}
