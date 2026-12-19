using System.Data.Common;
using System.Net;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Snugshelf.Core.Data;
using Snugshelf.Core.Entities;
using Snugshelf.Core.Events;
using Snugshelf.Core.Metadata;
using Snugshelf.Data;
using Snugshelf.IntegrationTests.Database;
using Snugshelf.IntegrationTests.Postgres;
using Snugshelf.LibraryTypes.Video;
using Snugshelf.Metadata.Items;
using Snugshelf.Server.Api;

namespace Snugshelf.IntegrationTests.Metadata;

/// <summary>
/// <c>PATCH /items/{id}</c> für den Metadaten-Editor (Plan <c>m2-metadata-editor</c>): <c>ItemsChanged</c> nach dem Commit
/// und nie bei Rollback, neuer Titel im Suchindex, <c>SortTitle</c> verschiebt den Buchstaben der A–Z-Facette,
/// <c>ContentRating</c> setzt die wirksame Stufe samt Nachkommen, User bekommen 403. Auf beiden Providern.
/// </summary>
public sealed class ItemPatchTests(PostgresFixture postgres)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    /// <summary>Lässt das nächste <c>UPDATE</c> auf <c>Item</c> nach dem Ausführen scheitern, EF rollt seine Transaktion zurück.</summary>
    private sealed class FailingItemUpdate : DbCommandInterceptor
    {
        public volatile bool Armed;

        private void Check(DbCommand command)
        {
            if (Armed && command.CommandText.Contains("UPDATE \"Item\" ", StringComparison.Ordinal))
            {
                Armed = false;
                throw new DbUpdateConcurrencyException("Test: the update fails after execution.");
            }
        }

        public override ValueTask<int> NonQueryExecutedAsync(DbCommand command, CommandExecutedEventData eventData, int result, CancellationToken cancellationToken = default)
        {
            Check(command);
            return ValueTask.FromResult(result);
        }

        public override ValueTask<DbDataReader> ReaderExecutedAsync(DbCommand command, CommandExecutedEventData eventData, DbDataReader result, CancellationToken cancellationToken = default)
        {
            Check(command);
            return ValueTask.FromResult(result);
        }
    }

    private static Task<ItemHost> StartAsync(DatabaseKind kind, PostgresFixture postgres, FailingItemUpdate? failing = null) =>
        ItemHost.StartAsync(kind, postgres, failing is null ? null : s => s.AddSingleton<IDbContextFactory<SnugshelfDbContext>>(sp =>
            new SnugshelfDbContextFactory(sp.GetRequiredService<IDatabaseProvider>(), sp.GetRequiredService<ILoggerFactory>(),
                b => b.AddInterceptors(new ForbiddenSqlGuard(), failing))));

    private static List<ItemsChanged> Record(ItemHost host, out IDisposable subscription)
    {
        var received = new List<ItemsChanged>();
        subscription = host.Host.Services.GetRequiredService<IEventBus>().Subscribe<ItemsChanged>(e =>
        {
            lock (received)
                received.Add(e);
        });
        return received;
    }

    private static Task<HttpResponseMessage> PatchAsync(ItemHost host, Guid id, object body, Guid? userId = null) =>
        host.SendAsync(HttpMethod.Patch, $"/items/{id}", body, userId);

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Patch_publishes_items_changed_after_the_commit_and_never_on_rollback(DatabaseKind kind)
    {
        var failing = new FailingItemUpdate();
        await using var host = await StartAsync(kind, postgres, failing);
        var folder = host.Folder("movies");
        var library = await host.CreateLibraryAsync("Movies", ItemHost.Movies, folder);
        var movie = await host.AddItemAsync(library.Id, VideoKinds.Movie, "Before", file: Path.Combine(folder, "m.mkv"));
        var received = Record(host, out var subscription);
        using var _ = subscription;

        var patched = await host.ReadAsync<ItemView>(await PatchAsync(host, movie.Id, new { title = "After", genres = new[] { "Drama" } }));
        Assert.Equal("After", patched.Title);
        var changed = Assert.Single(received);
        Assert.Equal(library.Id, changed.LibraryId);
        Assert.Equal([movie.Id], changed.ItemIds);

        // Gescheitertes Speichern nach dem UPDATE: 409, EF rollt zurück (mehrere Befehle, also in einer Transaktion), kein Event.
        received.Clear();
        failing.Armed = true;
        Assert.Equal(ItemService.ConflictCode,
            await ItemHost.CodeAsync(await PatchAsync(host, movie.Id, new { title = "Lost", genres = new[] { "Lost" }, version = patched.Version })));
        Assert.False(failing.Armed);
        await using (var db = await host.ContextAsync())
        {
            Assert.Equal("After", await db.Items.Where(i => i.Id == movie.Id).Select(i => i.Title).SingleAsync(Ct));
            Assert.False(await db.Genres.AnyAsync(g => g.Name == "Lost", Ct));
        }
        Assert.Empty(received);

        // Abgelehnt vor dem Speichern (veraltete Version, ungültiges Feld): kein Event.
        Assert.Equal(ItemService.ConflictCode, await ItemHost.CodeAsync(await PatchAsync(host, movie.Id, new { title = "X", version = patched.Version - 1 })));
        Assert.Equal(ItemErrors.FieldInvalid, await ItemHost.CodeAsync(await PatchAsync(host, movie.Id, new { year = 1000 })));
        Assert.Empty(received);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task New_title_is_found_by_the_search_and_the_old_one_is_not(DatabaseKind kind)
    {
        await using var host = await StartAsync(kind, postgres);
        var folder = host.Folder("movies");
        var library = await host.CreateLibraryAsync("Movies", ItemHost.Movies, folder);
        var movie = await host.AddItemAsync(library.Id, VideoKinds.Movie, "Placeholder", file: Path.Combine(folder, "m.mkv"));

        await host.ReadAsync<ItemView>(await PatchAsync(host, movie.Id, new { title = "Moonrise Kingdom" }));

        async Task<List<Guid>> SearchAsync(string q) =>
            [.. (await host.ReadAsync<SearchResult>(await host.SendAsync(HttpMethod.Get, "/search?q=" + Uri.EscapeDataString(q)))).Items.Select(i => i.Id)];
        Assert.Equal([movie.Id], await SearchAsync("moonrise"));
        Assert.Empty(await SearchAsync("placeholder"));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Sort_title_moves_the_item_to_another_letter(DatabaseKind kind)
    {
        await using var host = await StartAsync(kind, postgres);
        var folder = host.Folder("movies");
        var library = await host.CreateLibraryAsync("Movies", ItemHost.Movies, folder);
        var movie = await host.AddItemAsync(library.Id, VideoKinds.Movie, "The Matrix", file: Path.Combine(folder, "m.mkv"));
        await host.AddItemAsync(library.Id, VideoKinds.Movie, "Alien", file: Path.Combine(folder, "a.mkv"));
        var lib = $"libraryId={library.Id}";

        async Task<IReadOnlyList<FacetCount>> LettersAsync() =>
            (await host.ReadAsync<ItemFacets>(await host.SendAsync(HttpMethod.Get, $"/items/facets?{lib}"))).Letters;
        Assert.Equal([new FacetCount("A", 1), new FacetCount("T", 1)], await LettersAsync());

        var patched = await host.ReadAsync<ItemView>(await PatchAsync(host, movie.Id, new { sortTitle = "Matrix" }));
        Assert.Equal("The Matrix", patched.Title);
        Assert.Contains("sortTitle", patched.LockedFields!);
        Assert.Equal([new FacetCount("A", 1), new FacetCount("M", 1)], await LettersAsync());
        var page = await host.ReadAsync<ItemCardPage>(await host.SendAsync(HttpMethod.Get, $"/items?{lib}&startAt=M"));
        Assert.Equal(movie.Id, page.Items[0].Id);

        // Ein neuer Titel lässt den festen Sortiertitel stehen.
        await host.ReadAsync<ItemView>(await PatchAsync(host, movie.Id, new { title = "Zion" }));
        Assert.Equal([new FacetCount("A", 1), new FacetCount("M", 1)], await LettersAsync());
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Content_rating_sets_the_effective_rating_of_the_descendants_and_reports_them(DatabaseKind kind)
    {
        await using var host = await StartAsync(kind, postgres);
        var folder = host.Folder("shows");
        var library = await host.CreateLibraryAsync("Shows", ItemHost.Shows, folder);
        var show = await host.AddItemAsync(library.Id, VideoKinds.Show, "Show");
        var season = await host.AddItemAsync(library.Id, VideoKinds.Season, "Show S1", show.Id, index: 1);
        var episode = await host.AddItemAsync(library.Id, VideoKinds.Episode, "Show S1E1", season.Id, Path.Combine(folder, "e.mkv"), 1);
        var received = Record(host, out var subscription);
        using var _ = subscription;

        var patched = await host.ReadAsync<ItemView>(await PatchAsync(host, show.Id, new { contentRating = "US:TV-14" }));
        Assert.Equal(12, patched.EffectiveAgeRating);
        await using (var db = await host.ContextAsync())
        {
            var effective = await db.Items.Where(i => i.LibraryId == library.Id).ToDictionaryAsync(i => i.Id, i => i.EffectiveAgeRating, Ct);
            Assert.Equal(12, effective[season.Id]);
            Assert.Equal(12, effective[episode.Id]);
        }
        Assert.Equal(new[] { show.Id, season.Id, episode.Id }.Order(), Assert.Single(received).ItemIds.Order());
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Users_get_403_and_nothing_changes(DatabaseKind kind)
    {
        await using var host = await StartAsync(kind, postgres);
        var folder = host.Folder("movies");
        var library = await host.CreateLibraryAsync("Movies", ItemHost.Movies, folder);
        var movie = await host.AddItemAsync(library.Id, VideoKinds.Movie, "Mine", file: Path.Combine(folder, "m.mkv"));
        var user = await host.AddUserAsync();
        Assert.Equal(HttpStatusCode.OK, (await host.SendAsync(HttpMethod.Put, $"/users/{user}/libraries", new { libraryIds = new[] { library.Id } })).StatusCode);
        var received = Record(host, out var subscription);
        using var _ = subscription;

        Assert.Equal(HttpStatusCode.Forbidden, (await PatchAsync(host, movie.Id, new { title = "Theirs" }, user)).StatusCode);
        var view = await host.ReadAsync<ItemView>(await host.SendAsync(HttpMethod.Get, $"/items/{movie.Id}", userId: user));
        Assert.Equal("Mine", view.Title);
        Assert.Null(view.LockedFields);
        Assert.Empty(received);
    }
}
