using System.Data.Common;
using System.Net;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Time.Testing;
using Snugshelf.Addons.Abstractions.Metadata;
using Snugshelf.Addons.Abstractions.Providers;
using Snugshelf.Core.Data;
using Snugshelf.Core.Entities;
using Snugshelf.Core.Jobs;
using Snugshelf.Core.Metadata;
using Snugshelf.Core.Notices;
using Snugshelf.Data;
using Snugshelf.Data.Notices;
using Snugshelf.IntegrationTests.Database;
using Snugshelf.IntegrationTests.Images;
using Snugshelf.IntegrationTests.Metadata;
using Snugshelf.IntegrationTests.Postgres;
using Snugshelf.LibraryTypes.Video;
using Snugshelf.Metadata.Images;
using Snugshelf.Metadata.Items;
using Snugshelf.Metadata.Refresh;
using Snugshelf.Server.Addons;
using Snugshelf.Server.Addons.Registries;
using Snugshelf.Server.Api;

namespace Snugshelf.IntegrationTests.Addons;

/// <summary>
/// Metadata providers in the refresh, the fix-match and the person photos (D169): the books acceptance with the
/// <c>bookdb</c> fixture and with it disabled, the fill order of the effective list with <c>nfo</c>, <c>tmdb</c> and the
/// <c>fullmeta</c> fixture, provider failures, the time limit and outages, no provider call inside the refresh transaction, and local image paths.
/// Both providers.
/// </summary>
public sealed class MetadataProviderTests(PostgresFixture postgres)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static readonly ItemKind BookSeries = ItemKind.Parse("book-series");
    private static readonly ItemKind BookVolume = ItemKind.Parse("book-volume");
    private static readonly ItemKind Book = ItemKind.Parse("book");

    private const string MatrixJson = """{"id":603,"title":"The Matrix","overview":"From TMDB.","vote_average":8.2,"vote_count":100}""";

    private async Task<ItemHost> StartAsync(DatabaseKind kind, FakeWeb? web = null, Action<IServiceCollection>? services = null)
    {
        var db = await TestDatabase.CreateAsync(kind, postgres, Ct);
        await AddonFixtures.InstallAsync(db, AddonFixture.Full);
        await AddonFixtures.InstallAsync(db, AddonFixture.Library);
        return await AddonFixtures.StartAsync(db, s =>
        {
            FakeProviders.Use(s, web ?? new FakeWeb(), withTmdb: web is not null);
            services?.Invoke(s);
        });
    }

    private static async Task<ItemView> ItemAsync(ItemHost host, Guid id) =>
        await host.ReadAsync<ItemView>(await host.SendAsync(HttpMethod.Get, $"/items/{id}"));

    private static async Task<Job> RefreshAsync(ItemHost host, Guid itemId)
    {
        var accepted = await host.ReadAsync<JobAccepted>(await host.SendAsync(HttpMethod.Post, $"/items/{itemId}/refresh"), HttpStatusCode.Accepted);
        return await host.WaitForJobAsync(accepted.JobId);
    }

    private static long Counter(Job job, string key) =>
        JsonDocument.Parse(job.Result!).RootElement.TryGetProperty(key, out var value) ? value.GetInt64() : 0;

    private static async Task<MetaCalls> MetaCallsAsync(ItemHost host) =>
        await host.ReadAsync<MetaCalls>(await host.FullAsync(HttpMethod.Get, "meta-calls"));

    private static async Task ModeAsync(ItemHost host, string mode) =>
        Assert.Equal(HttpStatusCode.NoContent, (await host.FullAsync(HttpMethod.Post, $"meta-mode/{mode}")).StatusCode);

    /// <summary>A movie "The Matrix" with TMDB id 603 matched before (D119 term set), so no search runs.</summary>
    private static async Task<Item> MatrixAsync(ItemHost host, Guid libraryId, string? file = null, Guid? folderId = null)
    {
        var movie = await host.AddItemAsync(libraryId, VideoKinds.Movie, "The Matrix", file: file, folderId: folderId);
        await using var context = await host.ContextAsync();
        context.ExternalIds.Add(new ExternalId { ItemId = movie.Id, Provider = "tmdb", Value = "603" });
        await context.SaveChangesAsync(Ct);
        await context.Items.Where(i => i.Id == movie.Id).ExecuteUpdateAsync(s => s.SetProperty(i => i.MatchKey, "The Matrix|"), Ct);
        return movie;
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task A_book_series_takes_title_summary_id_poster_writer_photo_collection_and_volume_numbering(DatabaseKind kind)
    {
        await using var host = await StartAsync(kind);
        var root = host.Folder("books");
        var library = await host.CreateLibraryAsync("Books", "books", root);
        var series = await host.AddItemAsync(library.Id, BookSeries, "The Long Road");
        var volume = await host.AddItemAsync(library.Id, BookVolume, "Volume 1 folder", parentId: series.Id, index: 1);
        var book = await host.AddItemAsync(library.Id, Book, "first", parentId: volume.Id, index: 1, file: Path.Combine(root, "The Long Road", "Volume 1", "01 - first.pdf"));
        await using (var context = await host.ContextAsync())
            await context.Items.Where(i => i.Id == book.Id).ExecuteUpdateAsync(s => s.SetProperty(i => i.ParentIndexNumber, 1), Ct);

        await RefreshAsync(host, series.Id);

        var view = await ItemAsync(host, series.Id);
        Assert.Equal(("The Long Road", 2001, "A road that does not end."), (view.Title, view.Year, view.Summary));
        Assert.Equal(new Dictionary<string, string> { ["bookdb"] = "long-road" }, view.ExternalIds);
        Assert.Equal(["Fiction"], view.Genres);
        Assert.Equal(["Road Cycle"], view.Collections);
        Assert.Equal(ImageKind.Poster, Assert.Single(view.Images).Kind);
        var writer = Assert.Single(view.Credits!);
        Assert.Equal(("Ada Writer", CreditKind.Writer), (writer.Name, writer.Kind));
        Assert.NotNull(writer.PhotoUrl);
        Assert.Equal("Volume 1", (await ItemAsync(host, volume.Id)).Title);
        Assert.Equal("The Long Road 1.1", (await ItemAsync(host, book.Id)).Title);

        var images = host.Host.Services.GetRequiredService<ImageStore>();
        await using (var context = await host.ContextAsync())
        {
            var person = await context.People.AsNoTracking().SingleAsync(p => p.Name == "Ada Writer", Ct);
            Assert.Equal(("bookdb", "p1"), (person.ProviderId, person.ProviderKey));
            Assert.True(images.Exists(ImageStore.PersonPhotoPathFor("bookdb", person.ProfilePath!)));
            var collection = await context.Collections.AsNoTracking().SingleAsync(c => c.Name == "Road Cycle", Ct);
            Assert.Equal(("bookdb", "road-cycle"), (collection.ProviderId, collection.ProviderKey));
        }
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Fix_match_and_unmatched_use_the_providers_of_the_library(DatabaseKind kind)
    {
        await using var host = await StartAsync(kind);
        var library = await host.CreateLibraryAsync("Books", "books", host.Folder("books"));
        var series = await host.AddItemAsync(library.Id, BookSeries, "Tales");
        var volume = await host.AddItemAsync(library.Id, BookVolume, "Volume 1", parentId: series.Id, index: 1);
        await RefreshAsync(host, series.Id);

        var unmatched = await host.ReadAsync<ItemPage>(await host.SendAsync(HttpMethod.Get, $"/libraries/{library.Id}/unmatched"));
        Assert.Equal([series.Id], unmatched.Items.Select(i => i.Id));

        var candidates = await host.ReadAsync<List<MatchCandidate>>(await host.SendAsync(HttpMethod.Get, $"/items/{series.Id}/match/candidates?query=harbour"));
        var candidate = Assert.Single(candidates);
        Assert.Equal(("bookdb", "harbour", "Harbour Tales", (int?)1999), (candidate.Provider, candidate.Id, candidate.Title, candidate.Year));
        Assert.StartsWith("api/v1/images/provider/bookdb/harbour.png?", candidate.PosterUrl, StringComparison.Ordinal);
        Assert.Equal(ItemErrors.MatchInvalid, await ItemHost.CodeAsync(await host.SendAsync(HttpMethod.Get, $"/items/{series.Id}/match/candidates?query=harbour&provider=tmdb")));
        Assert.Equal(ItemErrors.MatchInvalid, await ItemHost.CodeAsync(await host.SendAsync(HttpMethod.Get, $"/items/{volume.Id}/match/candidates")));
        Assert.Equal(ItemErrors.MatchInvalid, await ItemHost.CodeAsync(await host.SendAsync(HttpMethod.Post, $"/items/{series.Id}/match", new { provider = "bookdb", value = "nope" })));
        Assert.Equal(ItemErrors.MatchInvalid, await ItemHost.CodeAsync(await host.SendAsync(HttpMethod.Post, $"/items/{series.Id}/match", new { provider = "tmdb", value = "603" })));

        var accepted = await host.ReadAsync<JobAccepted>(await host.SendAsync(HttpMethod.Post, $"/items/{series.Id}/match", new { provider = "bookdb", value = "harbour" }), HttpStatusCode.Accepted);
        await host.WaitForJobAsync(accepted.JobId);

        var view = await ItemAsync(host, series.Id);
        Assert.Equal(("Harbour Tales", "harbour"), (view.Title, view.ExternalIds["bookdb"]));
        Assert.Contains(LockedFields.ExternalIds, view.LockedFields!);
        Assert.Empty((await host.ReadAsync<ItemPage>(await host.SendAsync(HttpMethod.Get, $"/libraries/{library.Id}/unmatched"))).Items);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Without_an_active_provider_fix_match_answers_409_and_the_refresh_counts_no_provider(DatabaseKind kind)
    {
        await using var host = await StartAsync(kind);
        var library = await host.CreateLibraryAsync("Movies", ItemHost.Movies, host.Folder("movies"), new { metadataProviders = new[] { "fullmeta" } });
        var movie = await host.AddItemAsync(library.Id, VideoKinds.Movie, "The Matrix");
        await ModeAsync(host, "inactive");

        foreach (var response in new[]
        {
            await host.SendAsync(HttpMethod.Get, $"/items/{movie.Id}/match/candidates"),
            await host.SendAsync(HttpMethod.Post, $"/items/{movie.Id}/match", new { provider = "fullmeta", value = "matrix" }),
        })
        {
            Assert.Equal((HttpStatusCode.Conflict, ItemErrors.NoProvider), (response.StatusCode, await ItemHost.CodeAsync(response)));
        }
        var job = await RefreshAsync(host, movie.Id);

        Assert.Equal(1, Counter(job, MetadataRefreshJobHandler.NoProviderResult));
        var view = await ItemAsync(host, movie.Id);
        Assert.Equal(("The Matrix", (string?)null, (int?)null), (view.Title, view.Summary, view.Rating));
        Assert.Equal(0, (await MetaCallsAsync(host)).Calls);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task With_the_books_addon_disabled_a_books_refresh_counts_no_provider_and_keeps_the_items(DatabaseKind kind)
    {
        await using var host = await StartAsync(kind);
        var library = await host.CreateLibraryAsync("Books", "books", host.Folder("books"));
        var series = await host.AddItemAsync(library.Id, BookSeries, "The Long Road");
        await RefreshAsync(host, series.Id);
        Assert.Equal(HttpStatusCode.OK, (await host.SendAsync(HttpMethod.Put, $"/addons/{AddonFixture.Library.Id}/enabled", new { enabled = false })).StatusCode);

        var job = await RefreshAsync(host, series.Id);

        Assert.Equal(1, Counter(job, MetadataRefreshJobHandler.NoProviderResult));
        var view = await ItemAsync(host, series.Id);
        Assert.Equal(("The Long Road", 2001, "A road that does not end."), (view.Title, view.Year, view.Summary));
        Assert.Equal(new Dictionary<string, string> { ["bookdb"] = "long-road" }, view.ExternalIds);
        Assert.Equal(["Road Cycle"], view.Collections);
        foreach (var response in new[]
        {
            await host.SendAsync(HttpMethod.Get, $"/items/{series.Id}/match/candidates?query=harbour"),
            await host.SendAsync(HttpMethod.Post, $"/items/{series.Id}/match", new { provider = "bookdb", value = "harbour" }),
        })
        {
            Assert.Equal((HttpStatusCode.Conflict, ItemErrors.NoProvider), (response.StatusCode, await ItemHost.CodeAsync(response)));
        }
        var lists = JsonDocument.Parse(await (await host.SendAsync(HttpMethod.Get, "/discover/lists")).Content.ReadAsStringAsync(Ct));
        Assert.Equal(0, lists.RootElement.GetProperty("providers").GetArrayLength());
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Fields_fill_in_list_order_and_locked_fields_stay(DatabaseKind kind)
    {
        var web = new FakeWeb().Json("/3/movie/603", MatrixJson);
        await using var host = await StartAsync(kind, web);
        var root = host.Folder("a");
        var nfoFirst = await host.CreateLibraryAsync("NFO first", ItemHost.Movies, root, new { metadataProviders = new[] { "nfo", "tmdb", "fullmeta" } });
        var fullFirst = await host.CreateLibraryAsync("fullmeta first", ItemHost.Movies, host.Folder("b"), new { metadataProviders = new[] { "fullmeta", "tmdb" } });
        var folder = Path.Combine(root, "The Matrix (1999)");
        Directory.CreateDirectory(folder);
        var file = Path.Combine(folder, "The Matrix (1999).mkv");
        await File.WriteAllTextAsync(file, "", Ct);
        await File.WriteAllTextAsync(Path.Combine(folder, "The Matrix (1999).nfo"), "<movie><title>The Matrix</title><plot>From NFO.</plot></movie>", Ct);
        var first = await MatrixAsync(host, nfoFirst.Id, file, nfoFirst.Folders[0].Id);
        var second = await MatrixAsync(host, fullFirst.Id);
        var locked = await MatrixAsync(host, fullFirst.Id);
        await using (var context = await host.ContextAsync())
        {
            await context.Items.Where(i => i.Id == locked.Id).ExecuteUpdateAsync(s => s
                .SetProperty(i => i.Summary, "Mine.").SetProperty(i => i.LockedFields, LockedFields.Write([LockedFields.Summary])), Ct);
        }

        foreach (var id in new[] { first.Id, second.Id, locked.Id })
            await RefreshAsync(host, id);

        var a = await ItemAsync(host, first.Id);
        var b = await ItemAsync(host, second.Id);
        var c = await ItemAsync(host, locked.Id);
        Assert.Equal(("The Matrix", "From NFO.", (int?)82), (a.Title, a.Summary, a.Rating));
        Assert.Equal(["full-tag"], a.Tags);
        Assert.Equal(("The Matrix", "Summary from fullmeta.", (int?)77), (b.Title, b.Summary, b.Rating));
        Assert.Equal(["full-tag"], b.Tags);
        Assert.Equal(("Mine.", (int?)77), (c.Summary, c.Rating));
        Assert.Equal(new Dictionary<string, string> { ["fullmeta"] = "matrix", ["tmdb"] = "603" }, b.ExternalIds);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task A_throwing_addon_provider_leaves_the_other_fields_and_notifies_once_for_two_items(DatabaseKind kind)
    {
        var web = new FakeWeb().Json("/3/movie/603", MatrixJson);
        await using var host = await StartAsync(kind, web);
        var library = await host.CreateLibraryAsync("Movies", ItemHost.Movies, host.Folder("movies"), new { metadataProviders = new[] { "tmdb", "fullmeta" } });
        var first = await MatrixAsync(host, library.Id);
        var second = await MatrixAsync(host, library.Id);
        await ModeAsync(host, "throws");

        await RefreshAsync(host, first.Id);
        await RefreshAsync(host, second.Id);

        foreach (var id in new[] { first.Id, second.Id })
        {
            var view = await ItemAsync(host, id);
            Assert.Equal(("From TMDB.", (int?)82), (view.Summary, view.Rating));
            Assert.Empty(view.Tags);
        }
        await using var context = await host.ContextAsync();
        var notices = await context.AdminNotices.AsNoTracking().Where(n => n.Code == AddonErrors.HandlerFailed).ToListAsync(Ct);
        Assert.Equal(AddonFixture.Full.Id, Assert.Single(notices).Scope);
        Assert.False(await context.AdminNotices.AnyAsync(n => n.Code == MetadataRefreshJobHandler.ProviderUnavailableNotice, Ct));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task A_late_addon_provider_hits_its_time_limit_leaves_the_other_fields_and_notifies_once_for_two_items(DatabaseKind kind)
    {
        var clock = new FakeTimeProvider(SnugshelfDbContext.TruncateToMicroseconds(DateTimeOffset.UtcNow));
        var web = new FakeWeb().Json("/3/movie/603", MatrixJson);
        await using var host = await StartAsync(kind, web, s => s.AddSingleton<TimeProvider>(clock));
        var library = await host.CreateLibraryAsync("Movies", ItemHost.Movies, host.Folder("movies"), new { metadataProviders = new[] { "tmdb", "fullmeta" } });
        var first = await MatrixAsync(host, library.Id);
        var second = await MatrixAsync(host, library.Id);
        await ModeAsync(host, "slow");

        await RefreshPastTheLimitAsync(host, clock, first.Id);
        await RefreshPastTheLimitAsync(host, clock, second.Id);

        foreach (var id in new[] { first.Id, second.Id })
        {
            var view = await ItemAsync(host, id);
            Assert.Equal(("From TMDB.", (int?)82), (view.Summary, view.Rating));
            Assert.Empty(view.Tags);
            Assert.Equal(new Dictionary<string, string> { ["tmdb"] = "603" }, view.ExternalIds);
        }
        await using var context = await host.ContextAsync();
        var notices = await context.AdminNotices.AsNoTracking().Where(n => n.Code == AddonErrors.HandlerFailed).ToListAsync(Ct);
        Assert.Equal(AddonFixture.Full.Id, Assert.Single(notices).Scope);
        Assert.False(await context.AdminNotices.AnyAsync(n => n.Code == MetadataRefreshJobHandler.ProviderUnavailableNotice, Ct));
    }

    /// <summary>
    /// Refreshes the item and moves <paramref name="clock"/> by the addon time limit each time a further <c>fullmeta</c> call
    /// waits; the call itself waits five minutes on the same clock, so only the limit ends it.
    /// </summary>
    private static async Task<Job> RefreshPastTheLimitAsync(ItemHost host, FakeTimeProvider clock, Guid itemId)
    {
        // Read before the refresh starts: a call counted here already would never move the clock.
        var seen = (await MetaCallsAsync(host)).Calls;
        var accepted = await host.ReadAsync<JobAccepted>(await host.SendAsync(HttpMethod.Post, $"/items/{itemId}/refresh"), HttpStatusCode.Accepted);
        var deadline = DateTime.UtcNow + ItemHost.Wait;
        while (DateTime.UtcNow < deadline)
        {
            await using (var context = await host.ContextAsync())
            {
                if (await context.Jobs.AsNoTracking().AnyAsync(j => j.Id == accepted.JobId && j.State != JobState.Queued && j.State != JobState.Running, Ct))
                    break;
            }
            var calls = (await MetaCallsAsync(host)).Calls;
            if (calls > seen)
            {
                seen = calls;
                clock.Advance(ContractMetadataProviders.RefreshTimeout);
            }
            else
            {
                await Task.Delay(20, Ct);
            }
        }
        return await host.WaitForJobAsync(accepted.JobId);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task An_outage_keeps_the_stored_values_without_a_notice(DatabaseKind kind)
    {
        await using var host = await StartAsync(kind);
        var library = await host.CreateLibraryAsync("Movies", ItemHost.Movies, host.Folder("movies"), new { metadataProviders = new[] { "fullmeta" } });
        var movie = await host.AddItemAsync(library.Id, VideoKinds.Movie, "The Matrix");
        await RefreshAsync(host, movie.Id);
        await ModeAsync(host, "outage");

        await RefreshAsync(host, movie.Id);

        var view = await ItemAsync(host, movie.Id);
        Assert.Equal(("Summary from fullmeta.", (int?)77), (view.Summary, view.Rating));
        Assert.Equal(["full-tag"], view.Tags);
        Assert.Equal(new Dictionary<string, string> { ["fullmeta"] = "matrix" }, view.ExternalIds);
        // Match and data in the first refresh, then only data: the stored own key needs no new match.
        Assert.Equal(3, (await MetaCallsAsync(host)).Calls);
        await using var context = await host.ContextAsync();
        Assert.Empty(await context.AdminNotices.AsNoTracking().Select(n => n.Code).ToListAsync(Ct));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task No_addon_provider_is_called_while_the_refresh_transaction_is_open(DatabaseKind kind)
    {
        var probe = new RefreshTransactionProbe();
        await using var host = await StartAsync(kind, services: s => s.AddSingleton<IDbContextFactory<SnugshelfDbContext>>(sp => new SnugshelfDbContextFactory(
            sp.GetRequiredService<IDatabaseProvider>(), sp.GetRequiredService<ILoggerFactory>(),
            b => b.AddInterceptors(new ForbiddenSqlGuard(), probe), sp.GetRequiredService<TimeProvider>())));
        probe.Observer = host.Host.Services.GetRequiredService<AddonRegistry>().Addons.Single(a => a.Id == AddonFixture.Full.Id)
            .Services.GetRequiredService<IObserver<bool>>();
        var library = await host.CreateLibraryAsync("Movies", ItemHost.Movies, host.Folder("movies"), new { metadataProviders = new[] { "fullmeta" } });
        var movie = await host.AddItemAsync(library.Id, VideoKinds.Movie, "The Matrix");

        await RefreshAsync(host, movie.Id);

        Assert.True(probe.Opened > 0);
        Assert.Equal(new MetaCalls("normal", 2, 0), await MetaCallsAsync(host));
        Assert.Equal("Summary from fullmeta.", (await ItemAsync(host, movie.Id)).Summary);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task A_file_provider_that_fails_only_in_the_write_pass_raises_its_notice_after_the_transaction(DatabaseKind kind)
    {
        // The first call is the one of the prefetch, the second runs inside the refresh transaction.
        var spec = new ProviderCaseSpec([new MetadataSpec("casefiles", ReadsFiles: true, Failure: CaseFailures.Throws, FailsFrom: 2)]);
        var (db, addon) = await LoaderContributionTests.InstallCaseAsync(postgres, kind, typeof(ProviderCaseAddon),
            new JsonObject { ["metadataProviders"] = new JsonArray("casefiles") },
            new Dictionary<string, string> { ["en"] = """{ "metadataProviders.casefiles": "Case files" }""" }, ">=1.4 <2");
        await File.WriteAllTextAsync(Path.Combine(AddonFixtures.Folder(db, addon), ProviderCaseSpec.FileName),
            JsonSerializer.Serialize(spec, ProviderCaseSpec.Json), Ct);
        var probe = new RefreshTransactionProbe { Observer = new IgnoringObserver() };
        NoticeTimes? notices = null;
        await using var host = await AddonFixtures.StartAsync(db, s =>
        {
            s.AddSingleton<IDbContextFactory<SnugshelfDbContext>>(sp => new SnugshelfDbContextFactory(
                sp.GetRequiredService<IDatabaseProvider>(), sp.GetRequiredService<ILoggerFactory>(),
                b => b.AddInterceptors(new ForbiddenSqlGuard(), probe), sp.GetRequiredService<TimeProvider>()));
            s.AddSingleton<IAdminNotices>(sp => notices = new NoticeTimes(ActivatorUtilities.CreateInstance<AdminNoticeService>(sp), probe));
        });
        var root = host.Folder("movies");
        var library = await host.CreateLibraryAsync("Movies", ItemHost.Movies, root, new { metadataProviders = new[] { "casefiles" } });
        var movie = await host.AddItemAsync(library.Id, VideoKinds.Movie, "Film", file: Path.Combine(root, "Film.mkv"), folderId: library.Folders[0].Id);

        await RefreshAsync(host, movie.Id);

        Assert.True(probe.Opened > 0);
        var (code, scope, inTransaction, written) = Assert.Single(notices!.Raised);
        Assert.Equal((AddonErrors.HandlerFailed, addon.Id, false), (code, scope, inTransaction));
        await written;
        Assert.Equal($"Addon {addon.Id} failed in data of metadata provider 'casefiles': InvalidOperationException: The case provider is switched to fail.",
            Assert.Single(await host.NoticesAsync(AddonErrors.HandlerFailed)).Message);
    }

    [Fact]
    public async Task A_file_read_ends_after_10_seconds_a_network_call_after_30_and_a_search_after_5()
    {
        var clock = new FakeTimeProvider(SnugshelfDbContext.TruncateToMicroseconds(DateTimeOffset.UtcNow));
        var spec = new ProviderCaseSpec(
            [new MetadataSpec("casefiles", ReadsFiles: true, Failure: CaseFailures.Hangs), new MetadataSpec("casenet", Failure: CaseFailures.Hangs)]);
        var (db, addon) = await LoaderContributionTests.InstallCaseAsync(postgres, DatabaseKind.Sqlite, typeof(ProviderCaseAddon),
            new JsonObject { ["metadataProviders"] = new JsonArray("casefiles", "casenet") },
            new Dictionary<string, string> { ["en"] = """{ "metadataProviders.casefiles": "Case files", "metadataProviders.casenet": "Case net" }""" }, ">=1.4 <2");
        await File.WriteAllTextAsync(Path.Combine(AddonFixtures.Folder(db, addon), ProviderCaseSpec.FileName),
            JsonSerializer.Serialize(spec, ProviderCaseSpec.Json), Ct);
        await using var host = await AddonFixtures.StartAsync(db, s => s.AddSingleton<TimeProvider>(clock));
        var providers = host.Host.Services.GetRequiredService<Snugshelf.Metadata.Providers.IMetadataProviders>();
        var query = new MetadataQuery { Kind = "movie", Title = "Film", Language = "en-US", RatingCountry = "US" };
        var moment = TimeSpan.FromMilliseconds(1);

        var files = providers.Find("casefiles")!.GetAsync(query, Ct);
        var network = providers.Find("casenet")!.GetAsync(query, Ct);
        var search = providers.Find("casenet")!.SearchAsync(new MetadataSearch { Kind = "movie", Text = "Film", Language = "en-US" }, Ct);

        clock.Advance(TimeSpan.FromSeconds(5) - moment);
        Assert.False(search.IsCompleted);
        clock.Advance(moment);
        await Assert.ThrowsAsync<ProviderUnavailableException>(() => search);
        clock.Advance(TimeSpan.FromSeconds(5) - moment);
        Assert.False(files.IsCompleted);
        clock.Advance(moment);
        await Assert.ThrowsAsync<ProviderUnavailableException>(() => files);
        clock.Advance(TimeSpan.FromSeconds(20) - moment);
        Assert.False(network.IsCompleted);
        clock.Advance(moment);
        await Assert.ThrowsAsync<ProviderUnavailableException>(() => network);
    }

    /// <summary>
    /// A show "Harbor" with season 1 and episode 1x1 below <c>Harbor/Season 01</c>; the show and the episode carry stored
    /// <c>fullfiles</c> ids, the show a stored title too. The library lists only <paramref name="providers"/>.
    /// </summary>
    private static async Task<(Item Show, Item Season, Item Episode, string ShowFolder, string EpisodeFile)> HarborAsync(ItemHost host, params string[] providers)
    {
        var root = host.Folder("shows");
        var library = await host.CreateLibraryAsync("Shows", ItemHost.Shows, root, new { metadataProviders = providers });
        var showFolder = Path.Combine(root, "Harbor");
        var seasonFolder = Path.Combine(showFolder, "Season 01");
        Directory.CreateDirectory(seasonFolder);
        var file = Path.Combine(seasonFolder, "Harbor S01E01.mkv");
        await File.WriteAllTextAsync(file, "", Ct);
        var show = await host.AddItemAsync(library.Id, VideoKinds.Show, "Harbor");
        var season = await host.AddItemAsync(library.Id, VideoKinds.Season, "Season 1", parentId: show.Id, index: 1);
        var episode = await host.AddItemAsync(library.Id, VideoKinds.Episode, "Episode 1", parentId: season.Id, index: 1, file: file,
            folderId: library.Folders[0].Id);
        await using var context = await host.ContextAsync();
        context.ExternalIds.AddRange(
            new ExternalId { ItemId = show.Id, Provider = "fullfiles", Value = "old-show" },
            new ExternalId { ItemId = episode.Id, Provider = "fullfiles", Value = "old-episode" });
        await context.SaveChangesAsync(Ct);
        await context.Items.Where(i => i.Id == episode.Id).ExecuteUpdateAsync(s => s.SetProperty(i => i.ParentIndexNumber, 1), Ct);
        return (show, season, episode, showFolder, file);
    }

    private static async Task WriteSidecarsAsync(string showFolder, string episodeFile)
    {
        await File.WriteAllTextAsync(Path.Combine(showFolder, "fullfiles.json"), """
            {
              "show": { "title": "Harbor Lights", "summary": "A harbor from the sidecar.", "ids": { "fullfiles": "harbor" },
                        "actors": [ { "name": "Ada Actor", "personKey": "p7" } ] },
              "seasons": { "1": { "title": "First Tide", "summary": "Season one from the sidecar." } }
            }
            """, Ct);
        await File.WriteAllTextAsync(Path.ChangeExtension(episodeFile, ".fullfiles.json"), """
            { "title": "Arrival", "summary": "Episode one from the sidecar.", "ids": { "fullfiles": "harbor-1x1" } }
            """, Ct);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task A_file_reading_addon_provider_fills_show_season_and_episode_from_its_sidecars_and_its_ids_replace_stored_ones(DatabaseKind kind)
    {
        await using var host = await StartAsync(kind);
        var (show, season, episode, showFolder, file) = await HarborAsync(host, "fullfiles");
        await WriteSidecarsAsync(showFolder, file);

        await RefreshAsync(host, show.Id);

        var showView = await ItemAsync(host, show.Id);
        Assert.Equal(("Harbor Lights", "A harbor from the sidecar."), (showView.Title, showView.Summary));
        Assert.Equal(new Dictionary<string, string> { ["fullfiles"] = "harbor" }, showView.ExternalIds);
        Assert.Equal("Ada Actor", Assert.Single(showView.Credits!).Name);
        var seasonView = await ItemAsync(host, season.Id);
        Assert.Equal(("First Tide", "Season one from the sidecar."), (seasonView.Title, seasonView.Summary));
        var episodeView = await ItemAsync(host, episode.Id);
        Assert.Equal(("Arrival", "Episode one from the sidecar."), (episodeView.Title, episodeView.Summary));
        Assert.Equal(new Dictionary<string, string> { ["fullfiles"] = "harbor-1x1" }, episodeView.ExternalIds);
        await using var context = await host.ContextAsync();
        var person = await context.People.AsNoTracking().SingleAsync(p => p.Name == "Ada Actor", Ct);
        Assert.Equal(("fullmeta", "p7"), (person.ProviderId, person.ProviderKey));
        Assert.Empty(await context.AdminNotices.AsNoTracking().Select(n => n.Code).ToListAsync(Ct));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task A_throwing_file_reading_addon_provider_fails_alone_keeps_its_stored_ids_and_the_refresh_continues(DatabaseKind kind)
    {
        await using var host = await StartAsync(kind);
        var (show, season, episode, showFolder, file) = await HarborAsync(host, "fullfiles", "nfo");
        await WriteSidecarsAsync(showFolder, file);
        await File.WriteAllTextAsync(Path.Combine(showFolder, "tvshow.nfo"), "<tvshow><title>Harbor from NFO</title></tvshow>", Ct);
        await ModeAsync(host, "files-throws");

        await RefreshAsync(host, show.Id);

        var showView = await ItemAsync(host, show.Id);
        Assert.Equal(("Harbor from NFO", (string?)null), (showView.Title, showView.Summary));
        Assert.Equal(new Dictionary<string, string> { ["fullfiles"] = "old-show" }, showView.ExternalIds);
        Assert.Equal(("Season 1", (string?)null), ((await ItemAsync(host, season.Id)).Title, (await ItemAsync(host, season.Id)).Summary));
        var episodeView = await ItemAsync(host, episode.Id);
        Assert.Equal(new Dictionary<string, string> { ["fullfiles"] = "old-episode" }, episodeView.ExternalIds);
        Assert.Null(episodeView.Summary);
        await using var context = await host.ContextAsync();
        var notices = await context.AdminNotices.AsNoTracking().Where(n => n.Code == AddonErrors.HandlerFailed).ToListAsync(Ct);
        Assert.Equal(AddonFixture.Full.Id, Assert.Single(notices).Scope);
        Assert.False(await context.AdminNotices.AnyAsync(n => n.Code == MetadataRefreshJobHandler.ProviderUnavailableNotice, Ct));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Without_nfo_in_the_list_the_local_poster_and_nfo_are_not_read(DatabaseKind kind)
    {
        await using var host = await StartAsync(kind, new FakeWeb());
        var root = host.Folder("movies");
        var library = await host.CreateLibraryAsync("Movies", ItemHost.Movies, root, new { metadataProviders = new[] { "tmdb" } });
        var folder = Path.Combine(root, "The Matrix (1999)");
        Directory.CreateDirectory(folder);
        var file = Path.Combine(folder, "The Matrix (1999).mkv");
        await File.WriteAllTextAsync(file, "", Ct);
        await File.WriteAllTextAsync(Path.Combine(folder, "The Matrix (1999).nfo"), "<movie><title>From NFO</title></movie>", Ct);
        await File.WriteAllBytesAsync(Path.Combine(folder, "poster.png"), ArtProvider.Png, Ct);
        var movie = await host.AddItemAsync(library.Id, VideoKinds.Movie, "The Matrix 1999", file: file, folderId: library.Folders[0].Id);

        await RefreshAsync(host, movie.Id);

        var view = await ItemAsync(host, movie.Id);
        Assert.Equal("The Matrix 1999", view.Title);
        Assert.Empty(view.Images);
    }

    [Fact]
    public async Task Local_image_paths_outside_the_library_folders_and_links_pointing_out_are_refused()
    {
        ArtProvider art = null!;
        await using var host = await StartAsync(DatabaseKind.Sqlite, services: s => art = ArtProvider.AddTo(s));
        var root = host.Folder("movies");
        var library = await host.CreateLibraryAsync("Movies", ItemHost.Movies, root, new { metadataProviders = new[] { "artdb" } });
        var folder = Path.Combine(root, "Film");
        Directory.CreateDirectory(folder);
        var outside = host.Folder("elsewhere");
        Directory.CreateDirectory(outside);
        var outsideFile = Path.Combine(outside, "poster.png");
        await File.WriteAllBytesAsync(outsideFile, ArtProvider.Png, Ct);
        var link = Path.Combine(folder, "backdrop.png");
        File.CreateSymbolicLink(link, outsideFile);
        var inside = Path.Combine(folder, "logo.png");
        await File.WriteAllBytesAsync(inside, ArtProvider.Png, Ct);
        art.Images.AddRange([
            new MetadataImage(MetadataImageKinds.Poster, localPath: outsideFile),
            new MetadataImage(MetadataImageKinds.Backdrop, localPath: link),
            new MetadataImage(MetadataImageKinds.Logo, localPath: inside),
        ]);
        var movie = await host.AddItemAsync(library.Id, VideoKinds.Movie, "Film", file: Path.Combine(folder, "Film.mkv"), folderId: library.Folders[0].Id);

        await RefreshAsync(host, movie.Id);

        Assert.Equal(ImageKind.Logo, Assert.Single((await ItemAsync(host, movie.Id)).Images).Kind);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Two_providers_with_the_same_photo_key_store_two_photo_files(DatabaseKind kind)
    {
        ArtProvider art = null!;
        await using var host = await StartAsync(kind, services: s => art = ArtProvider.AddTo(s));
        var movies = await host.CreateLibraryAsync("Movies", ItemHost.Movies, host.Folder("movies"), new { metadataProviders = new[] { "artdb" } });
        var books = await host.CreateLibraryAsync("Books", "books", host.Folder("books"));
        var movie = await host.AddItemAsync(movies.Id, VideoKinds.Movie, "Film");
        var series = await host.AddItemAsync(books.Id, BookSeries, "The Long Road");

        await RefreshAsync(host, movie.Id);
        await RefreshAsync(host, series.Id);
        var downloads = art.Downloads;
        await RefreshAsync(host, movie.Id);

        var images = host.Host.Services.GetRequiredService<ImageStore>();
        await using var context = await host.ContextAsync();
        var people = await context.People.AsNoTracking().Where(p => p.ProviderKey == "p1").OrderBy(p => p.ProviderId).ToListAsync(Ct);
        Assert.Equal([("artdb", ArtProvider.Writer), ("bookdb", "Ada Writer")], people.Select(p => (p.ProviderId!, p.Name)));
        var paths = people.Select(p => ImageStore.PersonPhotoPathFor(p.ProviderId!, p.ProfilePath!)).ToList();
        Assert.NotEqual(paths[0], paths[1]);
        Assert.All(paths, path => Assert.True(images.Exists(path), path));
        Assert.Equal(downloads, art.Downloads);
    }

    /// <summary>Tells the <c>fullmeta</c> fixture while a transaction the metadata refresh opened is open.</summary>
    private sealed class RefreshTransactionProbe : DbTransactionInterceptor
    {
        private readonly System.Collections.Concurrent.ConcurrentDictionary<DbTransaction, bool> _open = new();
        private int _opened;

        public IObserver<bool>? Observer { get; set; }

        public int Opened => Volatile.Read(ref _opened);

        public bool IsOpen => !_open.IsEmpty;

        // The refresh job opens its per-item transaction directly, so its handler is on the stack of the start.
        private void Started(DbTransaction transaction)
        {
            if (Observer is null || !Environment.StackTrace.Contains("Snugshelf.Metadata.Refresh.", StringComparison.Ordinal))
                return;
            _open[transaction] = true;
            Interlocked.Increment(ref _opened);
            Observer.OnNext(true);
        }

        private void Ended(DbTransaction transaction)
        {
            if (_open.TryRemove(transaction, out _))
                Observer?.OnNext(false);
        }

        public override DbTransaction TransactionStarted(DbConnection connection, TransactionEndEventData eventData, DbTransaction result)
        {
            Started(result);
            return result;
        }

        public override ValueTask<DbTransaction> TransactionStartedAsync(DbConnection connection, TransactionEndEventData eventData, DbTransaction result,
            CancellationToken cancellationToken = default)
        {
            Started(result);
            return ValueTask.FromResult(result);
        }

        public override void TransactionCommitted(DbTransaction transaction, TransactionEndEventData eventData) => Ended(transaction);

        public override Task TransactionCommittedAsync(DbTransaction transaction, TransactionEndEventData eventData, CancellationToken cancellationToken = default)
        {
            Ended(transaction);
            return Task.CompletedTask;
        }

        public override void TransactionRolledBack(DbTransaction transaction, TransactionEndEventData eventData) => Ended(transaction);

        public override Task TransactionRolledBackAsync(DbTransaction transaction, TransactionEndEventData eventData, CancellationToken cancellationToken = default)
        {
            Ended(transaction);
            return Task.CompletedTask;
        }

        public override void TransactionFailed(DbTransaction transaction, TransactionErrorEventData eventData) => Ended(transaction);

        public override Task TransactionFailedAsync(DbTransaction transaction, TransactionErrorEventData eventData, CancellationToken cancellationToken = default)
        {
            Ended(transaction);
            return Task.CompletedTask;
        }
    }

    private sealed class IgnoringObserver : IObserver<bool>
    {
        public void OnNext(bool value)
        {
        }

        public void OnCompleted()
        {
        }

        public void OnError(Exception error)
        {
        }
    }

    /// <summary>The real notices with, per notice, whether a refresh transaction was open when it was raised and its write.</summary>
    private sealed class NoticeTimes(IAdminNotices inner, RefreshTransactionProbe probe) : IAdminNotices
    {
        public System.Collections.Concurrent.ConcurrentQueue<(string Code, string Scope, bool InTransaction, Task Written)> Raised { get; } = new();

        public Task<AdminNoticeView> RaiseAsync(AdminNoticeSeverity severity, string code, string scope, string message, CancellationToken cancellationToken)
        {
            var open = probe.IsOpen;
            var written = inner.RaiseAsync(severity, code, scope, message, cancellationToken);
            Raised.Enqueue((code, scope, open, written));
            return written;
        }
    }

    private sealed record MetaCalls(string Mode, int Calls, int CallsInTransaction);
}
