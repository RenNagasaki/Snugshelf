using System.Net;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using SkiaSharp;
using Snugshelf.Core.Data;
using Snugshelf.Core.Entities;
using Snugshelf.Core.Events;
using Snugshelf.Core.Items;
using Snugshelf.Core.Jobs;
using Snugshelf.Core.Security;
using Snugshelf.Data.Items;
using Snugshelf.IntegrationTests.Database;
using Snugshelf.IntegrationTests.Postgres;
using Snugshelf.Metadata.Images;
using Snugshelf.Metadata.Items;
using Snugshelf.Metadata.Refresh;
using Snugshelf.Server.Api;
using Snugshelf.Server.Events;
using Snugshelf.Server.Libraries;

namespace Snugshelf.IntegrationTests.Metadata;

/// <summary>
/// Altersfreigabe (Plan m1-age, DATA_MODEL „Altersfreigabe“, D66 Punkte 4, 5, 7, 11): <c>AgeRating</c> und
/// <c>EffectiveAgeRating</c> aus Refresh und <c>PATCH /items</c>, Wechsel von <c>RatingCountry</c>, <c>VisibleItemsFor</c>
/// und der Sichtbarkeits-Cache je Provider, Sicherheitstests für Bilder, Items und Events.
/// </summary>
public sealed class AgeRatingTests(PostgresFixture postgres)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private sealed record Ratings(string? ContentRating, int? AgeRating, int? EffectiveAgeRating);

    private static async Task<Ratings> RatingsAsync(ItemHost host, Guid itemId)
    {
        await using var context = await host.ContextAsync();
        return await context.Items.AsNoTracking().Where(i => i.Id == itemId)
            .Select(i => new Ratings(i.ContentRating, i.AgeRating, i.EffectiveAgeRating)).SingleAsync(Ct);
    }

    /// <summary>User mit Zugriff auf die Bibliothek, Altersfreigabe über die API.</summary>
    private static async Task<Guid> UserAsync(ItemHost host, Guid libraryId, object? restrictions = null)
    {
        var user = await host.AddUserAsync();
        Assert.Equal(HttpStatusCode.OK, (await host.SendAsync(HttpMethod.Put, $"/users/{user}/libraries", new { libraryIds = new[] { libraryId } })).StatusCode);
        if (restrictions is not null)
            await PatchUserAsync(host, user, restrictions);
        return user;
    }

    private static async Task PatchUserAsync(ItemHost host, Guid user, object body)
    {
        var response = await host.SendAsync(HttpMethod.Patch, $"/users/{user}", body);
        Assert.True(response.StatusCode == HttpStatusCode.OK, await response.Content.ReadAsStringAsync(Ct));
    }

    private static async Task<List<string>> VisibleTitlesAsync(ItemHost host, Guid user)
    {
        var viewer = (await host.Host.Services.GetRequiredService<IItemVisibilityCache>().GetViewerAsync(user, Ct))!;
        await using var context = await host.ContextAsync();
        return await context.VisibleItemsFor(viewer).OrderBy(i => i.Title).Select(i => i.Title).ToListAsync(Ct);
    }

    private static async Task PatchItemAsync(ItemHost host, Guid itemId, string contentRating) =>
        await host.ReadAsync<ItemView>(await host.SendAsync(HttpMethod.Patch, $"/items/{itemId}", new { contentRating }));

    private static async Task RefreshAsync(ItemHost host, Guid itemId)
    {
        var accepted = await host.ReadAsync<JobAccepted>(await host.SendAsync(HttpMethod.Post, $"/items/{itemId}/refresh"), HttpStatusCode.Accepted);
        await host.WaitForJobAsync(accepted.JobId);
    }

    private static async Task<Item> MovieWithTmdbIdAsync(ItemHost host, Guid libraryId, string title, string tmdbId)
    {
        var movie = await host.AddItemAsync(libraryId, ItemKind.Movie, title);
        await using var context = await host.ContextAsync();
        context.ExternalIds.Add(new ExternalId { ItemId = movie.Id, Provider = "tmdb", Value = tmdbId });
        await context.SaveChangesAsync(Ct);
        return movie;
    }

    private static string MovieJson(string releases) =>
        $$$"""{"id":603,"title":"The Matrix","release_dates":{"results":[{{{releases}}}]}}""";

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Max_age_unrated_policy_and_inherited_stages_decide_visibility(DatabaseKind kind)
    {
        await using var host = await ItemHost.StartAsync(kind, postgres);
        var library = await host.CreateLibraryAsync("Mixed", ItemHost.Shows, host.Folder("mixed"));
        var show = await host.AddItemAsync(library.Id, ItemKind.Show, "Show");
        var season = await host.AddItemAsync(library.Id, ItemKind.Season, "Show S1", show.Id, index: 1);
        var episode = await host.AddItemAsync(library.Id, ItemKind.Episode, "Show S1E1", season.Id, index: 1);
        var unrated = await host.AddItemAsync(library.Id, ItemKind.Show, "Unrated");
        var adult = await host.AddItemAsync(library.Id, ItemKind.Show, "Adult");

        // PATCH /items bewertet über die Tabelle (Präfix-Land, sonst das Land der Bibliothek) und vererbt an Staffel und Episode.
        await PatchItemAsync(host, show.Id, "US:TV-14");
        await PatchItemAsync(host, adult.Id, "DE:FSK 16");
        Assert.Equal(new Ratings("US:TV-14", 12, 12), await RatingsAsync(host, show.Id));
        Assert.Equal(new Ratings(null, null, 12), await RatingsAsync(host, season.Id));
        Assert.Equal(new Ratings(null, null, 12), await RatingsAsync(host, episode.Id));
        Assert.Equal(16, (await RatingsAsync(host, adult.Id)).EffectiveAgeRating);

        var cache = host.Host.Services.GetRequiredService<IItemVisibilityCache>();
        var unlimited = await UserAsync(host, library.Id);
        Assert.Equal(["Adult", "Show", "Show S1", "Show S1E1", "Unrated"], await VisibleTitlesAsync(host, unlimited));

        var kid = await UserAsync(host, library.Id, new { maxAge = 12 });
        Assert.Equal(["Show", "Show S1", "Show S1E1"], await VisibleTitlesAsync(host, kid));
        Assert.True(await cache.CanSeeItemAsync(kid, episode.Id, Ct));
        Assert.False(await cache.CanSeeItemAsync(kid, adult.Id, Ct));
        Assert.False(await cache.CanSeeItemAsync(kid, unrated.Id, Ct));

        await PatchUserAsync(host, kid, new { unratedPolicy = "show" });
        Assert.Equal(["Show", "Show S1", "Show S1E1", "Unrated"], await VisibleTitlesAsync(host, kid));
        Assert.True(await cache.CanSeeItemAsync(kid, unrated.Id, Ct));

        // Eine eigene Stufe der Episode schlägt die geerbte; die Serie höher bewertet: auch die Episode verschwindet (Cache verworfen).
        await PatchItemAsync(host, episode.Id, "US:TV-MA");
        Assert.Equal(["Show", "Show S1", "Unrated"], await VisibleTitlesAsync(host, kid));
        await PatchItemAsync(host, episode.Id, "");
        Assert.True(await cache.CanSeeItemAsync(kid, episode.Id, Ct));
        await PatchItemAsync(host, show.Id, "US:TV-MA");
        Assert.Equal(new Ratings(null, null, 18), await RatingsAsync(host, episode.Id));
        Assert.False(await cache.CanSeeItemAsync(kid, episode.Id, Ct));
        Assert.Equal(["Unrated"], await VisibleTitlesAsync(host, kid));

        await PatchUserAsync(host, kid, new { clearMaxAge = true });
        Assert.Equal(["Adult", "Show", "Show S1", "Show S1E1", "Unrated"], await VisibleTitlesAsync(host, kid));
        Assert.True(await cache.CanSeeItemAsync(kid, adult.Id, Ct));

        // Admins: gespeichert, ohne Wirkung (D66 Punkt 5).
        var admin = await host.AddUserAsync(UserRole.Admin);
        await PatchUserAsync(host, admin, new { maxAge = 0 });
        Assert.True(await cache.CanSeeItemAsync(admin, adult.Id, Ct));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Show_refresh_rates_the_show_and_passes_the_stage_to_episodes(DatabaseKind kind)
    {
        await using var host = await ItemHost.StartAsync(kind, postgres);
        var root = host.Folder("shows");
        var library = await host.CreateLibraryAsync("Shows", ItemHost.Shows, root);
        var showFolder = Path.Combine(root, "Show (2020)");
        var seasonFolder = Path.Combine(showFolder, "Season 01");
        Directory.CreateDirectory(seasonFolder);
        await File.WriteAllTextAsync(Path.Combine(showFolder, "tvshow.nfo"), "<tvshow><title>Show</title><mpaa>DE:FSK 16</mpaa></tvshow>", Ct);
        var show = await host.AddItemAsync(library.Id, ItemKind.Show, "Show");
        var season = await host.AddItemAsync(library.Id, ItemKind.Season, "Season 1", show.Id, index: 1);
        var file = Path.Combine(seasonFolder, "Show - S01E01.mkv");
        await File.WriteAllTextAsync(file, "", Ct);
        var episode = await host.AddItemAsync(library.Id, ItemKind.Episode, "Episode 1", season.Id, file, 1, library.Folders[0].Id);
        var kid = await UserAsync(host, library.Id, new { maxAge = 12, unratedPolicy = "show" });
        var cache = host.Host.Services.GetRequiredService<IItemVisibilityCache>();
        Assert.True(await cache.CanSeeItemAsync(kid, episode.Id, Ct));

        await RefreshAsync(host, show.Id);

        Assert.Equal(new Ratings("DE:FSK 16", 16, 16), await RatingsAsync(host, show.Id));
        Assert.Equal(16, (await RatingsAsync(host, season.Id)).EffectiveAgeRating);
        Assert.Equal(new Ratings(null, null, 16), await RatingsAsync(host, episode.Id));
        // Der Refresh verwirft nach dem Commit: Der eben noch sichtbare Eintrag gilt nicht mehr.
        Assert.False(await cache.CanSeeItemAsync(kid, episode.Id, Ct));
        Assert.Empty(await VisibleTitlesAsync(host, kid));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Rating_country_change_refreshes_and_keeps_the_old_prefixed_value(DatabaseKind kind)
    {
        var web = new FakeWeb().Json("/3/movie/603", MovieJson("""{"iso_3166_1":"US","release_dates":[{"certification":"PG-13"}]}"""));
        await using var host = await ItemHost.StartAsync(kind, postgres, s => FakeProviders.Use(s, web));
        var library = await host.CreateLibraryAsync("Movies", ItemHost.Movies, host.Folder("movies"));
        Assert.Equal("US", library.RatingCountry);
        var movie = await MovieWithTmdbIdAsync(host, library.Id, "Matrix", "603");
        await RefreshAsync(host, movie.Id);
        Assert.Equal(new Ratings("US:PG-13", 12, 12), await RatingsAsync(host, movie.Id));
        var kid = await UserAsync(host, library.Id, new { maxAge = 12 });
        var cache = host.Host.Services.GetRequiredService<IItemVisibilityCache>();
        Assert.True(await cache.CanSeeItemAsync(kid, movie.Id, Ct));

        // Wechsel US → DE: ein metadata-refresh der Bibliothek mit Standard-Parametern. TMDB hat keine DE-Freigabe, der alte
        // Rohwert bleibt mit Präfix und wird über die US-Tabelle bewertet (D66 Punkt 11): sichtbar für MaxAge=12.
        var folders = library.Folders.Select(f => f.Path).ToArray();
        await host.ReadAsync<LibraryView>(await host.SendAsync(HttpMethod.Put, $"/libraries/{library.Id}", new { name = "Movies", folders, ratingCountry = "DE" }));
        await host.WaitForIdleAsync(JobKinds.MetadataRefresh);
        await using (var context = await host.ContextAsync())
        {
            var job = await context.Jobs.AsNoTracking().Where(j => j.Kind == JobKinds.MetadataRefresh).OrderByDescending(j => j.CreatedAt).FirstAsync(Ct);
            Assert.Equal((JobTargetTypes.Library, (Guid?)library.Id, JobState.Succeeded), (job.TargetType, job.TargetId, job.State));
            Assert.DoesNotContain("\"orderingChanged\":true", job.Parameters, StringComparison.Ordinal);
        }
        Assert.Equal(new Ratings("US:PG-13", 12, 12), await RatingsAsync(host, movie.Id));
        Assert.True(await cache.CanSeeItemAsync(kid, movie.Id, Ct));

        // TMDB nicht erreichbar: ebenso.
        web.Down = true;
        await RefreshAsync(host, movie.Id);
        Assert.Equal(new Ratings("US:PG-13", 12, 12), await RatingsAsync(host, movie.Id));

        // TMDB liefert jetzt die DE-Freigabe: neue Stufe, der Cache verwirft nach dem Commit.
        web.Down = false;
        web.Json("/3/movie/603", MovieJson("""{"iso_3166_1":"US","release_dates":[{"certification":"PG-13"}]},{"iso_3166_1":"DE","release_dates":[{"certification":"16"}]}"""));
        await RefreshAsync(host, movie.Id);
        Assert.Equal(new Ratings("DE:16", 16, 16), await RatingsAsync(host, movie.Id));
        Assert.False(await cache.CanSeeItemAsync(kid, movie.Id, Ct));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Locked_rating_is_rated_again_and_unmapped_values_raise_a_notice(DatabaseKind kind)
    {
        await using var host = await ItemHost.StartAsync(kind, postgres);
        var library = await host.CreateLibraryAsync("Movies", ItemHost.Movies, host.Folder("movies"));
        var movie = await host.AddItemAsync(library.Id, ItemKind.Movie, "Film");
        await PatchItemAsync(host, movie.Id, "PG-13");
        Assert.Equal(new Ratings("PG-13", 12, 12), await RatingsAsync(host, movie.Id));

        var folders = library.Folders.Select(f => f.Path).ToArray();
        await host.ReadAsync<LibraryView>(await host.SendAsync(HttpMethod.Put, $"/libraries/{library.Id}", new { name = "Movies", folders, ratingCountry = "DE" }));
        await host.WaitForIdleAsync(JobKinds.MetadataRefresh);

        // Fest gesetzt bleibt der Rohwert, ohne Präfix bewertet ihn jetzt die DE-Tabelle: kein Treffer, keine Stufe, ein Hinweis.
        Assert.Equal(new Ratings("PG-13", null, null), await RatingsAsync(host, movie.Id));
        await using var context = await host.ContextAsync();
        var notice = await context.AdminNotices.AsNoTracking().SingleAsync(n => n.Code == MetadataRefreshJobHandler.RatingUnmappedNotice, Ct);
        Assert.Equal(library.Id.ToString(), notice.Scope);
        Assert.StartsWith("1 items", notice.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Images_above_the_age_limit_are_neither_served_nor_signed()
    {
        await using var host = await ItemHost.StartAsync(DatabaseKind.Sqlite, postgres);
        var root = host.Folder("movies");
        var library = await host.CreateLibraryAsync("Movies", ItemHost.Movies, root);
        var folder = Path.Combine(root, "Film (2001)");
        Directory.CreateDirectory(folder);
        var file = Path.Combine(folder, "Film (2001).mkv");
        await File.WriteAllTextAsync(file, "", Ct);
        await File.WriteAllTextAsync(Path.Combine(folder, "Film (2001).nfo"), "<movie><title>Film</title><mpaa>Rated R</mpaa></movie>", Ct);
        await File.WriteAllBytesAsync(Path.Combine(folder, "poster.jpg"), FakeWeb.Png(200, 300, SKColors.Red), Ct);
        var movie = await host.AddItemAsync(library.Id, ItemKind.Movie, "Film", file: file, folderId: library.Folders[0].Id);
        await RefreshAsync(host, movie.Id);
        Assert.Equal(18, (await RatingsAsync(host, movie.Id)).EffectiveAgeRating);
        var poster = Assert.Single((await host.ReadAsync<ItemView>(await host.SendAsync(HttpMethod.Get, $"/items/{movie.Id}"))).Images);

        var kid = await UserAsync(host, library.Id, new { maxAge = 16 });
        var signer = host.Host.Services.GetRequiredService<IMediaUrlSigner>();
        var url = $"/api/v1/images/{poster.Id}?st={Uri.EscapeDataString(signer.SignImage(kid, 0, poster.Id))}";
        async Task<List<SignedImage>> SignAsync() =>
            await host.ReadAsync<List<SignedImage>>(await host.SendAsync(HttpMethod.Post, "/images/sign", new { imageIds = new[] { poster.Id } }, userId: kid));

        Assert.Equal(HttpStatusCode.NotFound, (await host.Client.GetAsync(url, Ct)).StatusCode);
        Assert.Empty(await SignAsync());
        // Items-API (M2 Welle 0b): User lesen über VisibleItemsFor, das Item über der Grenze gibt es für sie nicht.
        Assert.Equal(HttpStatusCode.NotFound, (await host.SendAsync(HttpMethod.Get, $"/items/{movie.Id}", userId: kid)).StatusCode);
        Assert.Empty((await host.ReadAsync<ItemCardPage>(await host.SendAsync(HttpMethod.Get, $"/items?libraryId={library.Id}", userId: kid))).Items);

        // Grenze angehoben: Der Cache verwirft die Sicht nach dem Commit, das Bild kommt.
        await PatchUserAsync(host, kid, new { maxAge = 18 });
        Assert.Equal(HttpStatusCode.OK, (await host.Client.GetAsync(url, Ct)).StatusCode);
        Assert.Equal([poster.Id], (await SignAsync()).Select(s => s.Id));

        // Entfernt: für User verborgen, für Admins weiter da (Verhalten für Admins unverändert).
        await using (var context = await host.ContextAsync())
            await context.Items.Where(i => i.Id == movie.Id).ExecuteUpdateAsync(s => s.SetProperty(i => i.RemovedAt, DateTimeOffset.UtcNow), Ct);
        host.Host.Services.GetRequiredService<IEventBus>().Publish(new ItemsRemoved(library.Id, [movie.Id]));
        Assert.Equal(HttpStatusCode.NotFound, (await host.Client.GetAsync(url, Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await host.Client.GetAsync("/" + poster.Url, Ct)).StatusCode);
    }

    private sealed record TestItemEvent(Guid LibraryId, Guid ItemId, int? EffectiveAgeRating) : IItemClientEvent
    {
        public string EventType => "test-item";

        public object Data => new { ItemId };
    }

    [Fact]
    public async Task Item_events_follow_the_age_limit()
    {
        await using var host = await ItemHost.StartAsync(DatabaseKind.Sqlite, postgres);
        var library = await host.CreateLibraryAsync("Movies", ItemHost.Movies, host.Folder("movies"));
        var kid = await UserAsync(host, library.Id, new { maxAge = 12 });
        var visibility = (EventVisibility)host.Host.Services.GetRequiredService<IEventVisibility>();
        var subscriber = new EventSubscriber(kid, IsAdmin: false);

        Assert.True(visibility.CanSeeItem(subscriber, new TestItemEvent(library.Id, Guid.CreateVersion7(), 12)));
        Assert.False(visibility.CanSeeItem(subscriber, new TestItemEvent(library.Id, Guid.CreateVersion7(), 16)));
        Assert.False(visibility.CanSeeItem(subscriber, new TestItemEvent(library.Id, Guid.CreateVersion7(), null)));
        Assert.False(visibility.CanSeeItem(subscriber, new TestItemEvent(Guid.CreateVersion7(), Guid.CreateVersion7(), 0)));
        Assert.True(visibility.CanSeeItem(new EventSubscriber(host.AdminId, IsAdmin: true), new TestItemEvent(library.Id, Guid.CreateVersion7(), 18)));

        await PatchUserAsync(host, kid, new { unratedPolicy = "show" });
        Assert.True(visibility.CanSeeItem(subscriber, new TestItemEvent(library.Id, Guid.CreateVersion7(), null)));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Item_cache_shows_only_committed_ratings(DatabaseKind kind)
    {
        await using var host = await ItemHost.StartAsync(kind, postgres);
        var library = await host.CreateLibraryAsync("Movies", ItemHost.Movies, host.Folder("movies"));
        var movie = await host.AddItemAsync(library.Id, ItemKind.Movie, "Film");
        await PatchItemAsync(host, movie.Id, "DE:6");
        var kid = await UserAsync(host, library.Id, new { maxAge = 12 });
        var cache = host.Host.Services.GetRequiredService<IItemVisibilityCache>();
        Assert.True(await cache.CanSeeItemAsync(kid, movie.Id, Ct));

        // Offene Transaktion: Wer jetzt liest (auch nach einem Fehltreffer), sieht den alten Stand. Rollback → bleibt richtig.
        await using (var context = await host.ContextAsync())
        {
            await using var transaction = await context.Database.BeginTransactionAsync(Ct);
            await context.Items.Where(i => i.Id == movie.Id).ExecuteUpdateAsync(s => s.SetProperty(i => i.EffectiveAgeRating, 18), Ct);
            cache.InvalidateAll();
            Assert.True(await cache.CanSeeItemAsync(kid, movie.Id, Ct));
            await transaction.RollbackAsync(Ct);
        }
        Assert.True(await cache.CanSeeItemAsync(kid, movie.Id, Ct));

        // Commit, danach verwerfen (so machen es Refresh und PATCH): neuer Stand.
        await using (var context = await host.ContextAsync())
        {
            await using var transaction = await context.Database.BeginTransactionAsync(Ct);
            await context.Items.Where(i => i.Id == movie.Id).ExecuteUpdateAsync(s => s.SetProperty(i => i.EffectiveAgeRating, 18), Ct);
            await transaction.CommitAsync(Ct);
        }
        Assert.True(await cache.CanSeeItemAsync(kid, movie.Id, Ct));
        cache.InvalidateItems([movie.Id]);
        Assert.False(await cache.CanSeeItemAsync(kid, movie.Id, Ct));
    }

    [Fact]
    public async Task Library_deletion_hides_cached_items_after_the_commit()
    {
        await using var host = await ItemHost.StartAsync(DatabaseKind.Sqlite, postgres);
        var library = await host.CreateLibraryAsync("Movies", ItemHost.Movies, host.Folder("movies"));
        var movie = await host.AddItemAsync(library.Id, ItemKind.Movie, "Film");
        var user = await UserAsync(host, library.Id);
        var cache = host.Host.Services.GetRequiredService<IItemVisibilityCache>();
        Assert.True(await cache.CanSeeItemAsync(user, movie.Id, Ct));

        Assert.Equal(HttpStatusCode.Accepted, (await host.SendAsync(HttpMethod.Delete, $"/libraries/{library.Id}")).StatusCode);

        Assert.False(await cache.CanSeeItemAsync(user, movie.Id, Ct));
    }
}
