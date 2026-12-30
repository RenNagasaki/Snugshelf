using System.Net;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Snugshelf.Addons.Abstractions.Metadata;
using Snugshelf.Core.Data;
using Snugshelf.Core.Entities;
using Snugshelf.Core.Jobs;
using Snugshelf.Core.Metadata;
using Snugshelf.Core.Metadata.Providers;
using Snugshelf.Import.Watchlists;
using Snugshelf.IntegrationTests.Addons.FirstParty;
using Snugshelf.IntegrationTests.Addons.Loading;
using Snugshelf.IntegrationTests.Database;
using Snugshelf.IntegrationTests.Metadata;
using Snugshelf.IntegrationTests.Postgres;
using Snugshelf.LibraryTypes.Video;
using Snugshelf.Metadata.Items;
using Snugshelf.Metadata.Refresh;
using Snugshelf.Server.Addons;
using Snugshelf.Tests.Shared.FirstParty;

namespace Snugshelf.IntegrationTests.Addons;

/// <summary>
/// Libraries that list the reserved provider <c>tmdb</c> on hosts without it (<see cref="ReservedProviders"/>): refresh,
/// unmatched list, admin content, item answers, recommendations and watchlist keep its identity keys, ordering and
/// catalogue ids. And the library notices of a first-party provider, a throwaway addon under the id of the owner. Both providers.
/// </summary>
public sealed class AbsentReservedProviderTests(PostgresFixture postgres)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static readonly TestFirstPartyBundle BundleWithoutTmdb = new(TestFirstPartyBundle.FoldersWithout(AddonFixtures.TmdbId));

    internal static void WithoutTmdb(IServiceCollection services) => services.UseFirstPartyBundle(BundleWithoutTmdb);

    private async Task<ItemHost> StartAsync(DatabaseKind kind)
    {
        var db = await TestDatabase.CreateAsync(kind, postgres, Ct);
        await AddonFixtures.InstallAsync(db, AddonFixture.Full);
        await AddonFixtures.InstallAsync(db, AddonFixture.Library);
        return await AddonFixtures.StartAsync(db, WithoutTmdb);
    }

    /// <summary>A library that stored <paramref name="providers"/> while all of them were registered.</summary>
    private static async Task<(Guid Id, Guid FolderId, string Root)> LibraryAsync(ItemHost host, string name, string type, params string[] providers)
    {
        var root = host.Folder(name);
        var library = await host.CreateLibraryAsync(name, type, root);
        var settings = new JsonObject { [CoreLibrarySettings.MetadataProviders] = new JsonArray([.. providers.Select(p => (JsonNode)p)]) }.ToJsonString();
        await using var db = await host.ContextAsync();
        await db.Libraries.Where(l => l.Id == library.Id).ExecuteUpdateAsync(s => s.SetProperty(l => l.Settings, settings), Ct);
        return (library.Id, library.Folders[0].Id, root);
    }

    private static async Task AddIdsAsync(ItemHost host, params (Guid ItemId, string Provider, string Value)[] ids)
    {
        await using var db = await host.ContextAsync();
        db.ExternalIds.AddRange(ids.Select(i => new ExternalId { ItemId = i.ItemId, Provider = i.Provider, Value = i.Value }));
        await db.SaveChangesAsync(Ct);
    }

    private static async Task<Dictionary<string, string>> IdsAsync(ItemHost host, Guid itemId)
    {
        await using var db = await host.ContextAsync();
        return await db.ExternalIds.AsNoTracking().Where(e => e.ItemId == itemId).ToDictionaryAsync(e => e.Provider, e => e.Value, Ct);
    }

    private static async Task<Job> RefreshAsync(ItemHost host, Guid libraryId, bool orderingChanged = false)
    {
        var queued = await host.Host.Services.GetRequiredService<IJobScheduler>().EnqueueAsync(
            JobRequest.Create(JobKinds.MetadataRefresh, JobTargetTypes.Library, libraryId, new MetadataRefreshJobParameters(OrderingChanged: orderingChanged)), Ct);
        return await host.WaitForJobAsync(queued.JobId);
    }

    private static string TaggedFile(string root, string name)
    {
        var folder = Path.Combine(root, name);
        Directory.CreateDirectory(folder);
        var file = Path.Combine(folder, name + ".mkv");
        File.WriteAllText(file, "");
        return file;
    }

    [Theory]
    [InlineData(DatabaseKind.Postgres, true)]
    [InlineData(DatabaseKind.Sqlite, true)]
    [InlineData(DatabaseKind.Postgres, false)]
    [InlineData(DatabaseKind.Sqlite, false)]
    public async Task A_moved_file_and_a_second_version_join_their_title_by_the_tmdb_tag_only_where_the_library_lists_tmdb(DatabaseKind kind, bool listed)
    {
        await using var host = await StartAsync(kind);
        var (library, folder, root) = await LibraryAsync(host, "movies", ItemHost.Movies, listed ? ["tmdb", "fullmeta"] : ["fullmeta"]);
        var gone = await host.AddItemAsync(library, VideoKinds.Movie, "Moved", removedAt: DateTimeOffset.UtcNow);
        var moved = await host.AddItemAsync(library, VideoKinds.Movie, "Moved", file: TaggedFile(root, "Moved (2010) {tmdb-160}"), folderId: folder);
        var first = await host.AddItemAsync(library, VideoKinds.Movie, "Twice", file: TaggedFile(root, "Twice (2011) {tmdb-170}"), folderId: folder);
        var second = await host.AddItemAsync(library, VideoKinds.Movie, "Twice", file: TaggedFile(root, "Twice (2011) {tmdb-170} - 4K"), folderId: folder);
        await AddIdsAsync(host, (gone.Id, "tmdb", "160"), (first.Id, "tmdb", "170"), (second.Id, "tmdb", "170"));

        var job = await RefreshAsync(host, library);

        await using var db = await host.ContextAsync();
        var active = await db.Items.AsNoTracking().Where(i => i.LibraryId == library && i.RemovedAt == null).Select(i => i.Id).ToListAsync(Ct);
        var result = JsonDocument.Parse(job.Result!).RootElement;
        Assert.Equal(new[] { listed ? gone.Id : moved.Id, first.Id }.Concat(listed ? [] : [second.Id]).Order(), active.Order());
        Assert.Equal(listed ? (1, 1) : (0, 0),
            (result.GetProperty(MetadataRefreshJobHandler.ReactivatedResult).GetInt32(), result.GetProperty(MetadataRefreshJobHandler.VersionsMergedResult).GetInt32()));
    }

    [Theory]
    [InlineData(DatabaseKind.Postgres, null, true)]
    [InlineData(DatabaseKind.Sqlite, null, true)]
    [InlineData(DatabaseKind.Postgres, "file", false)]
    [InlineData(DatabaseKind.Sqlite, "file", false)]
    public async Task Episodes_keep_their_tmdb_ids_under_the_default_ordering_and_lose_them_under_file_as_with_the_provider(
        DatabaseKind kind, string? ordering, bool kept)
    {
        await using var host = await StartAsync(kind);
        var (library, folder, root) = await LibraryAsync(host, "shows", ItemHost.Shows, "tmdb", "fullfiles");
        if (ordering is not null)
        {
            await using var db = await host.ContextAsync();
            var settings = JsonSerializer.Serialize(new { MetadataProviders = new[] { "tmdb", "fullfiles" }, EpisodeOrdering = ordering });
            await db.Libraries.Where(l => l.Id == library).ExecuteUpdateAsync(s => s.SetProperty(l => l.Settings, settings), Ct);
        }
        var show = await host.AddItemAsync(library, VideoKinds.Show, "Harbor");
        var season = await host.AddItemAsync(library, VideoKinds.Season, "Season 1", parentId: show.Id, index: 1);
        var file = Path.Combine(root, "Harbor", "Season 01", "Harbor S01E01.mkv");
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        await File.WriteAllTextAsync(file, "", Ct);
        var episode = await host.AddItemAsync(library, VideoKinds.Episode, "Episode 1", parentId: season.Id, index: 1, file: file, folderId: folder);
        await File.WriteAllTextAsync(Path.ChangeExtension(file, ".fullfiles.json"), """{ "title": "Arrival" }""", Ct);
        await AddIdsAsync(host, (show.Id, "tmdb", "500"), (episode.Id, "tmdb", "9001"), (episode.Id, "imdb", "tt0009001"));

        await RefreshAsync(host, library);

        Assert.Equal(new Dictionary<string, string> { ["tmdb"] = "500" }, await IdsAsync(host, show.Id));
        Assert.Equal(kept ? new Dictionary<string, string> { ["imdb"] = "tt0009001", ["tmdb"] = "9001" } : new() { ["imdb"] = "tt0009001" },
            await IdsAsync(host, episode.Id));
        await using var check = await host.ContextAsync();
        Assert.Equal("Arrival", await check.Items.Where(i => i.Id == episode.Id).Select(i => i.Title).SingleAsync(Ct));
        Assert.Empty(await check.AdminNotices.AsNoTracking().Select(n => n.Code).ToListAsync(Ct));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Titles_stay_matched_keep_their_catalogue_id_and_can_be_recommended(DatabaseKind kind)
    {
        await using var host = await StartAsync(kind);
        var library = (await host.CreateLibraryAsync("Movies", ItemHost.Movies, host.Folder("movies"))).Id;
        var both = await host.AddItemAsync(library, VideoKinds.Movie, "Both");
        var imdbOnly = await host.AddItemAsync(library, VideoKinds.Movie, "IMDb only");
        var broken = await host.AddItemAsync(library, VideoKinds.Movie, "No valid key");
        var none = await host.AddItemAsync(library, VideoKinds.Movie, "None");
        await AddIdsAsync(host, (both.Id, "tmdb", "603"), (both.Id, "bookdb", "long-road"), (imdbOnly.Id, "imdb", "tt0000001"), (broken.Id, "tmdb", "0603"));
        var friend = await host.AddUserAsync(UserRole.Admin);

        var unmatched = await host.ReadAsync<ItemPage>(await host.SendAsync(HttpMethod.Get, $"/libraries/{library}/unmatched"));
        var content = await host.ReadAsync<JsonObject>(await host.SendAsync(HttpMethod.Get, $"/admin/content?libraryId={library}&unmatched=true"));
        var ids = new List<string?>();
        foreach (var item in new[] { both, imdbOnly, broken, none })
            ids.Add((string?)(await host.ReadAsync<JsonObject>(await host.SendAsync(HttpMethod.Get, $"/items/{item.Id}")))["catalogueId"]);
        using var sent = await host.SendAsync(HttpMethod.Post, "/recommendations", new { itemId = both.Id, userIds = new[] { friend } });

        Assert.Equal([none.Id], unmatched.Items.Select(i => i.Id));
        Assert.Equal(["None"], content["items"]!.AsArray().Select(i => (string)i!["title"]!));
        Assert.Equal(["tmdb:603", null, null, null], ids);
        Assert.True(sent.IsSuccessStatusCode, await sent.Content.ReadAsStringAsync(Ct));
        await using var db = await host.ContextAsync();
        var stored = await db.Recommendations.AsNoTracking().SingleAsync(Ct);
        Assert.Equal((friend, "tmdb", "603"), (stored.ToUserId, stored.CatalogueProvider, stored.CatalogueKey));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Admin_content_shows_and_sorts_by_the_tmdb_id_and_takes_another_provider_only_without_one(DatabaseKind kind)
    {
        await using var host = await StartAsync(kind);
        var library = (await host.CreateLibraryAsync("Movies", ItemHost.Movies, host.Folder("movies"))).Id;
        var both = await host.AddItemAsync(library, VideoKinds.Movie, "Both");
        var tmdbOnly = await host.AddItemAsync(library, VideoKinds.Movie, "TMDB only");
        var bookdbOnly = await host.AddItemAsync(library, VideoKinds.Movie, "Bookdb only");
        await host.AddItemAsync(library, VideoKinds.Movie, "None");
        await AddIdsAsync(host, (both.Id, "tmdb", "603"), (both.Id, "bookdb", "a"), (tmdbOnly.Id, "tmdb", "99"), (bookdbOnly.Id, "bookdb", "long-road"));

        var content = await host.ReadAsync<JsonObject>(await host.SendAsync(HttpMethod.Get, $"/admin/content?libraryId={library}&sort=catalogueId"));

        Assert.Equal([("TMDB only", "tmdb:99"), ("Both", "tmdb:603"), ("Bookdb only", "bookdb:long-road"), ("None", null)],
            content["items"]!.AsArray().Select(i => ((string)i!["title"]!, (string?)i["catalogueId"])));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task A_watchlist_marks_titles_on_the_shelf_by_tmdb_keys_first_and_wishes_the_others(DatabaseKind kind)
    {
        await using var host = await StartAsync(kind);
        var library = (await host.CreateLibraryAsync("Movies", ItemHost.Movies, host.Folder("movies"))).Id;
        var unlisted = (await LibraryAsync(host, "plain", ItemHost.Movies, "fullmeta")).Id;
        var byImdb = await host.AddItemAsync(library, VideoKinds.Movie, "By IMDb");
        var byTmdb = await host.AddItemAsync(library, VideoKinds.Movie, "By TMDB");
        var elsewhere = await host.AddItemAsync(unlisted, VideoKinds.Movie, "Elsewhere");
        await AddIdsAsync(host, (byImdb.Id, "imdb", "tt0000001"), (byTmdb.Id, "tmdb", "603"), (elsewhere.Id, "tmdb", "700"));
        var at = new DateTimeOffset(2024, 3, 1, 12, 0, 0, TimeSpan.Zero);
        WatchlistEntry[] entries =
        [
            new(DiscoverKind.Movie, "By TMDB", 1999, [new WatchlistExternalId("imdb", "tt0000001"), new WatchlistExternalId("tmdb", "603")], at),
            new(DiscoverKind.Movie, "Elsewhere", 2000, [new WatchlistExternalId("tmdb", "700")], at),
            new(DiscoverKind.Movie, "Broken key", 2001, [new WatchlistExternalId("tmdb", "0700"), new WatchlistExternalId("imdb", "tt0000002")], at),
        ];

        var outcome = await host.Host.Services.GetRequiredService<WatchlistApplier>().ApplyAsync(host.AdminId, entries, false, Ct);

        Assert.Equal((1L, 1L, 0L), (outcome.OnShelf, outcome.Wishes, outcome.Unchanged));
        Assert.Equal(["Broken key"], outcome.Skipped.Select(s => s.Title));
        await using var db = await host.ContextAsync();
        Assert.Equal([(byTmdb.Id, (DateTimeOffset?)at)],
            (await db.UserItemStates.AsNoTracking().Where(s => s.UserId == host.AdminId).ToListAsync(Ct)).Select(s => (s.ItemId, s.WatchlistAddedAt)));
        var wish = await db.WatchlistWishes.AsNoTracking().SingleAsync(Ct);
        Assert.Equal(("tmdb", "700", "Elsewhere"), (wish.CatalogueProvider, wish.CatalogueKey, wish.Title));
    }

    [Theory]
    [InlineData(DatabaseKind.Postgres, false, CaseFailures.Outage)]
    [InlineData(DatabaseKind.Sqlite, false, CaseFailures.Outage)]
    [InlineData(DatabaseKind.Postgres, true, CaseFailures.Outage)]
    [InlineData(DatabaseKind.Sqlite, true, CaseFailures.Outage)]
    [InlineData(DatabaseKind.Sqlite, false, CaseFailures.Throws)]
    public async Task A_failing_first_party_provider_raises_the_library_notice_of_a_built_in_one(DatabaseKind kind, bool orderingChanged, string failure)
    {
        var spec = new ProviderCaseSpec([new MetadataSpec("tmdb", IdentityKeys: ["tmdb", "imdb", "tvdb"], Failure: failure)]);
        var first = await FirstPartyHost.CreateAsync(kind, postgres);
        var bundle = FirstPartyRulesTests.Bundle(first, ReservedProviders.TmdbAddonId, typeof(ProviderCaseAddon),
            new JsonObject { ["metadataProviders"] = new JsonArray("tmdb") }, """{ "metadataProviders.tmdb": "T" }""", """{ "metadataProviders.tmdb": "T" }""", spec);
        await using var host = await first.StartAsync(bundle);
        var library = await host.CreateLibraryAsync("Movies", ItemHost.Movies, host.Folder("movies"));
        var movie = await host.AddItemAsync(library.Id, VideoKinds.Movie, "Film");
        await AddIdsAsync(host, (movie.Id, "tmdb", "603"));

        await RefreshAsync(host, library.Id, orderingChanged);

        var (code, other) = orderingChanged
            ? (MetadataRefreshJobHandler.OrderingFailedNotice, MetadataRefreshJobHandler.ProviderUnavailableNotice)
            : (MetadataRefreshJobHandler.ProviderUnavailableNotice, MetadataRefreshJobHandler.OrderingFailedNotice);
        var notice = Assert.Single(await host.NoticesAsync(code));
        Assert.Equal((library.Id.ToString(), orderingChanged
                ? "The new episode ordering of library Movies could not be applied, metadata provider tmdb was not reachable. Refresh the library again."
                : "Metadata provider tmdb was not reachable while refreshing library Movies, stored metadata was kept."),
            (notice.Scope, notice.Message));
        Assert.Empty(await host.NoticesAsync(other));
        if (failure == CaseFailures.Outage)
            Assert.Empty(await host.NoticesAsync(AddonErrors.HandlerFailed));
        Assert.Equal(new Dictionary<string, string> { ["tmdb"] = "603" }, await IdsAsync(host, movie.Id));
    }
}
