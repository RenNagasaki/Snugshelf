using System.Net;
using System.Net.Http.Headers;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Snugshelf.Core.Cleanup;
using Snugshelf.Core.Data;
using Snugshelf.Core.Entities;
using Snugshelf.Core.Events;
using Snugshelf.LibraryTypes.Video;
using Snugshelf.Metadata.Items;
using Snugshelf.IntegrationTests.Database;
using Snugshelf.IntegrationTests.Metadata;
using Snugshelf.IntegrationTests.Postgres;
using Snugshelf.Server.Events;

namespace Snugshelf.IntegrationTests.Items;

/// <summary>
/// <c>/items</c> für User (M2 Welle 0b): nur über <c>VisibleItemsFor</c>, Admin-Felder nur für Admins, Karten mit Serie und
/// Benutzerstatus, <c>ETag</c> nach D17, 501 der Platzhalter, Client-Events mit Drossel. Auf beiden Providern.
/// </summary>
public sealed class ItemUserViewTests(PostgresFixture postgres)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static async Task<Guid> UserWithAccessAsync(ItemHost host, Guid libraryId)
    {
        var user = await host.AddUserAsync();
        Assert.Equal(HttpStatusCode.OK, (await host.SendAsync(HttpMethod.Put, $"/users/{user}/libraries", new { libraryIds = new[] { libraryId } })).StatusCode);
        return user;
    }

    private static async Task<(Guid Library, Item Show, Item Season, Item Episode, Item Movie)> SeedAsync(ItemHost host)
    {
        var shows = await host.CreateLibraryAsync("Shows", ItemHost.Shows, host.Folder("shows"));
        var show = await host.AddItemAsync(shows.Id, VideoKinds.Show, "Dark");
        var season = await host.AddItemAsync(shows.Id, VideoKinds.Season, "Staffel 1", show.Id, index: 1);
        var episode = await host.AddItemAsync(shows.Id, VideoKinds.Episode, "Geheimnisse", season.Id, Path.Combine(host.Folder("shows"), "e1.mkv"), 1);
        await host.AddItemAsync(shows.Id, VideoKinds.Episode, "Lügen", season.Id, Path.Combine(host.Folder("shows"), "e2.mkv"), 2);
        var hidden = await host.CreateLibraryAsync("Movies", ItemHost.Movies, host.Folder("movies"));
        var movie = await host.AddItemAsync(hidden.Id, VideoKinds.Movie, "Hidden", file: Path.Combine(host.Folder("movies"), "m.mkv"));
        await using var db = await host.ContextAsync();
        db.ItemImages.Add(new ItemImage { ItemId = episode.Id, Kind = ImageKind.Thumb, Path = "x/thumb" });
        await db.SaveChangesAsync(Ct);
        return (shows.Id, show, season, episode, movie);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Users_read_only_visible_items_without_admin_fields(DatabaseKind kind)
    {
        await using var host = await ItemHost.StartAsync(kind, postgres);
        var (library, show, season, episode, movie) = await SeedAsync(host);
        var user = await UserWithAccessAsync(host, library);
        await using (var db = await host.ContextAsync())
        {
            db.UserItemStates.Add(new UserItemState { UserId = user, ItemId = episode.Id, Watched = true, PlayCount = 1, Favorite = true });
            var tombstone = new MediaVersion { ItemId = episode.Id, Name = "old", RemovedAt = DateTimeOffset.UtcNow };
            db.MediaVersions.Add(tombstone);
            await db.SaveChangesAsync(Ct);
        }

        var shows = await host.ReadAsync<ItemCardPage>(await host.SendAsync(HttpMethod.Get, "/items?parentId=" + season.Id, userId: user));
        Assert.Equal(["Geheimnisse", "Lügen"], shows.Items.Select(i => i.Title));
        var card = shows.Items[0];
        Assert.Equal(show.Id, card.ShowId);
        Assert.Equal("Dark", card.ShowTitle);
        Assert.NotNull(card.Poster);
        Assert.StartsWith("api/v1/images/", card.Poster.Url, StringComparison.Ordinal);
        Assert.True(card.UserState.Watched);
        Assert.True(card.UserState.Favorite);
        Assert.Null(card.UserState.UnwatchedCount);

        var seasons = await host.ReadAsync<List<ItemCard>>(await host.SendAsync(HttpMethod.Get, $"/items/{show.Id}/children", userId: user));
        Assert.Equal(1, Assert.Single(seasons).UserState.UnwatchedCount);
        Assert.Equal("Dark", seasons[0].ShowTitle);
        var top = await host.ReadAsync<ItemCardPage>(await host.SendAsync(HttpMethod.Get, "/items?kind=show", userId: user));
        Assert.Equal(1, Assert.Single(top.Items).UserState.UnwatchedCount);

        var view = await host.ReadAsync<ItemView>(await host.SendAsync(HttpMethod.Get, $"/items/{episode.Id}", userId: user));
        Assert.Null(view.LockedFields);
        Assert.Null(view.AddedAtSource);
        Assert.Null(view.RemovedAt);
        Assert.Null(view.ReactivatedAt);
        Assert.Single(view.Versions);
        Assert.Equal(1, view.UserState.PlayCount);
        var admin = await host.ReadAsync<ItemView>(await host.SendAsync(HttpMethod.Get, $"/items/{episode.Id}"));
        Assert.NotNull(admin.LockedFields);
        Assert.NotNull(admin.AddedAtSource);

        // Ohne Zugriff auf die Bibliothek: 404 auf Detail und Kinder, leere Liste, includeRemoved wirkt nicht.
        Assert.Equal(HttpStatusCode.NotFound, (await host.SendAsync(HttpMethod.Get, $"/items/{movie.Id}", userId: user)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await host.SendAsync(HttpMethod.Get, $"/items/{movie.Id}/children", userId: user)).StatusCode);
        Assert.Empty((await host.ReadAsync<ItemCardPage>(await host.SendAsync(HttpMethod.Get, "/items?kind=movie&includeRemoved=true", userId: user))).Items);
        await using (var db = await host.ContextAsync())
            await db.Items.Where(i => i.Id == episode.Id).ExecuteUpdateAsync(u => u.SetProperty(i => i.RemovedAt, DateTimeOffset.UtcNow), Ct);
        host.Host.Services.GetRequiredService<Snugshelf.Core.Items.IItemVisibilityCache>().InvalidateItems([episode.Id]);
        Assert.Equal(HttpStatusCode.NotFound, (await host.SendAsync(HttpMethod.Get, $"/items/{episode.Id}", userId: user)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await host.SendAsync(HttpMethod.Get, $"/items/{episode.Id}")).StatusCode);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Etag_gives_304_until_the_generation_changes(DatabaseKind kind)
    {
        await using var host = await ItemHost.StartAsync(kind, postgres);
        var (library, _, season, episode, _) = await SeedAsync(host);
        var user = await UserWithAccessAsync(host, library);

        async Task<HttpResponseMessage> GetAsync(string url, EntityTagHeaderValue? tag)
        {
            var request = new HttpRequestMessage(HttpMethod.Get, "/api/v1" + url);
            request.Headers.Authorization = Snugshelf.Server.Tests.TestAuth.User(user);
            if (tag is not null)
                request.Headers.IfNoneMatch.Add(tag);
            return await host.Client.SendAsync(request, Ct);
        }

        foreach (var url in new[] { $"/items/{episode.Id}", $"/items/{season.Id}/children", "/items?kind=episode" })
        {
            var first = await GetAsync(url, null);
            Assert.Equal(HttpStatusCode.OK, first.StatusCode);
            var tag = first.Headers.ETag;
            Assert.NotNull(tag);
            Assert.Equal(HttpStatusCode.NotModified, (await GetAsync(url, tag)).StatusCode);

            // Passwortwechsel oder Widerruf: neue Generation, neue Bild-URLs, also 200 statt 304.
            await using (var db = await host.ContextAsync())
                await db.Users.Where(u => u.Id == user).ExecuteUpdateAsync(u => u.SetProperty(x => x.TokenGeneration, x => x.TokenGeneration + 1), Ct);
            Assert.Equal(HttpStatusCode.OK, (await GetAsync(url, tag)).StatusCode);
        }
    }

    [Fact]
    public async Task Unknown_sort_answers_400()
    {
        await using var host = await ItemHost.StartAsync(DatabaseKind.Sqlite, postgres);
        Assert.Equal(HttpStatusCode.BadRequest, (await host.SendAsync(HttpMethod.Get, "/items?sort=size")).StatusCode);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Item_events_are_throttled_per_library(DatabaseKind kind)
    {
        await using var host = await ItemHost.StartAsync(kind, postgres);
        var (library, show, season, episode, _) = await SeedAsync(host);
        var bus = host.Host.Services.GetRequiredService<IEventBus>();
        var publisher = host.Host.Services.GetRequiredService<ItemEventPublisher>();
        var received = new List<IClientEvent>();
        using var subscription = bus.Subscribe<IClientEvent>(e =>
        {
            lock (received)
                received.Add(e);
        });

        await publisher.PublishChangedAsync(library, [show.Id, episode.Id], TestContext.Current.CancellationToken);
        Assert.Equal([show.Id, episode.Id], received.OfType<ItemChangedEvent>().Select(e => e.ItemId));
        Assert.Empty(received.OfType<LibraryChangedEvent>());

        received.Clear();
        await publisher.PublishChangedAsync(library, [.. Enumerable.Range(0, 1000).Select(_ => Guid.CreateVersion7())], TestContext.Current.CancellationToken);
        Assert.Empty(received.OfType<ItemChangedEvent>());
        Assert.Equal(library, Assert.Single(received.OfType<LibraryChangedEvent>()).LibraryId);

        // Ein inzwischen verborgenes Item: kein Item-Event, die Listen der Bibliothek werden neu geladen.
        received.Clear();
        await publisher.PublishChangedAsync(library, [season.Id, Guid.CreateVersion7()], TestContext.Current.CancellationToken);
        Assert.Equal([season.Id], received.OfType<ItemChangedEvent>().Select(e => e.ItemId));
        Assert.Single(received.OfType<LibraryChangedEvent>());

        received.Clear();
        var from = Guid.CreateVersion7();
        await publisher.PublishMergedAsync(new ItemsMerged(library, [new MergedItem(from, show.Id)]), TestContext.Current.CancellationToken);
        var merged = Assert.Single(received.OfType<ItemMergedEvent>());
        Assert.Equal(from, merged.FromItemId);
        Assert.Equal(show.Id, merged.ItemId);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Cleanup_events_carry_rating_and_are_throttled_per_library(DatabaseKind kind)
    {
        await using var host = await ItemHost.StartAsync(kind, postgres);
        var (library, show, _, episode, _) = await SeedAsync(host);
        var bus = host.Host.Services.GetRequiredService<IEventBus>();
        var publisher = host.Host.Services.GetRequiredService<CleanupEventPublisher>();
        var received = new List<IClientEvent>();
        using var subscription = bus.Subscribe<IClientEvent>(e =>
        {
            lock (received)
                received.Add(e);
        });
        var deleteAt = DateTimeOffset.UtcNow.AddDays(7);

        // Je Item zählt der letzte Stand im Bündel.
        await publisher.PublishCandidatesAsync(
        [
            new CleanupCandidateChanged(Guid.CreateVersion7(), episode.Id, library, CleanupCandidateState.Pending, deleteAt),
            new CleanupCandidateChanged(Guid.CreateVersion7(), show.Id, library, CleanupCandidateState.Pending, deleteAt),
            new CleanupCandidateChanged(Guid.CreateVersion7(), episode.Id, library, CleanupCandidateState.Kept, null),
        ], Ct);
        var events = received.OfType<CleanupCandidateClientEvent>().OrderBy(e => e.ItemId == show.Id).ToList();
        Assert.Equal([(episode.Id, CleanupCandidateState.Kept), (show.Id, CleanupCandidateState.Pending)], events.Select(e => (e.ItemId, e.State)));
        Assert.All(events, e => Assert.Equal(library, e.LibraryId));
        Assert.Empty(received.OfType<LibraryChangedEvent>());

        received.Clear();
        await publisher.PublishCandidatesAsync([.. Enumerable.Range(0, 60)
            .Select(_ => new CleanupCandidateChanged(Guid.CreateVersion7(), Guid.CreateVersion7(), library, CleanupCandidateState.Released, null))], Ct);
        Assert.Empty(received.OfType<CleanupCandidateClientEvent>());
        Assert.Equal(library, Assert.Single(received.OfType<LibraryChangedEvent>()).LibraryId);

        // Verborgenes Item: kein Kandidaten-Event, die Bibliothek lädt neu.
        received.Clear();
        await publisher.PublishCandidatesAsync([new CleanupCandidateChanged(Guid.CreateVersion7(), Guid.CreateVersion7(), library, CleanupCandidateState.Deleted, null)], Ct);
        Assert.Empty(received.OfType<CleanupCandidateClientEvent>());
        Assert.Single(received.OfType<LibraryChangedEvent>());

        // Lauf-Events kommen sofort über den Bus.
        received.Clear();
        var run = Guid.CreateVersion7();
        bus.Publish(new CleanupRunChanged(run, null, CleanupRunState.Succeeded, null, 2, 100));
        var runEvent = Assert.Single(received.OfType<CleanupRunClientEvent>());
        Assert.Equal((run, CleanupRunState.Succeeded, 2, 100L), (runEvent.RunId, runEvent.State, runEvent.Items, runEvent.Bytes));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Cards_and_views_carry_the_cleanup_badge_rule_names_only_for_admins(DatabaseKind kind)
    {
        await using var host = await ItemHost.StartAsync(kind, postgres);
        var (library, _, season, episode, _) = await SeedAsync(host);
        var user = await UserWithAccessAsync(host, library);
        var other = await UserWithAccessAsync(host, library);
        var deleteAt = new DateTimeOffset(2030, 1, 2, 3, 4, 5, TimeSpan.Zero);
        await using (var db = await host.ContextAsync())
        {
            var rule = new CleanupRule { Name = "Alt", NameKey = User.NormalizeName("Alt"), Action = CleanupAction.MoveToTrash, CreatedAt = deleteAt, ChangedAt = deleteAt };
            db.CleanupRules.Add(rule);
            var candidate = new CleanupCandidate { ItemId = episode.Id, LibraryId = library, DeleteAt = deleteAt, Action = CleanupAction.MoveToTrash, CreatedAt = deleteAt, ChangedAt = deleteAt };
            db.CleanupCandidates.Add(candidate);
            db.CleanupCandidateRules.Add(new CleanupCandidateRule { CandidateId = candidate.Id, RuleId = rule.Id });
            // Erledigter Kandidat zählt nicht, fremde Markierung nicht, eigene abgelaufene nicht.
            db.CleanupCandidates.Add(new CleanupCandidate { ItemId = season.Id, LibraryId = library, State = CleanupCandidateState.Released, DeleteAt = deleteAt, CreatedAt = deleteAt, ChangedAt = deleteAt });
            db.KeepMarks.Add(new KeepMark { ItemId = episode.Id, UserId = user, CreatedAt = deleteAt });
            db.KeepMarks.Add(new KeepMark { ItemId = season.Id, UserId = other, CreatedAt = deleteAt });
            db.KeepMarks.Add(new KeepMark { ItemId = season.Id, UserId = user, CreatedAt = deleteAt, ExpiresAt = DateTimeOffset.UtcNow.AddDays(-1) });
            await db.SaveChangesAsync(Ct);
        }

        var cards = await host.ReadAsync<ItemCardPage>(await host.SendAsync(HttpMethod.Get, "/items?parentId=" + season.Id, userId: user));
        Assert.Equal([deleteAt, null], cards.Items.Select(c => c.DeleteAt));
        var view = await host.ReadAsync<ItemView>(await host.SendAsync(HttpMethod.Get, $"/items/{episode.Id}", userId: user));
        Assert.Equal(new CleanupBadge(deleteAt, CleanupAction.MoveToTrash, KeptByMe: true, KeptByMeUntil: null, Locked: false, RuleNames: null), view.Cleanup! with { RuleNames = null });
        Assert.Null(view.Cleanup!.RuleNames);
        Assert.False((await host.ReadAsync<ItemView>(await host.SendAsync(HttpMethod.Get, $"/items/{episode.Id}", userId: other))).Cleanup!.KeptByMe);
        Assert.Null((await host.ReadAsync<ItemView>(await host.SendAsync(HttpMethod.Get, $"/items/{season.Id}", userId: user))).Cleanup);
        var admin = await host.ReadAsync<ItemView>(await host.SendAsync(HttpMethod.Get, $"/items/{episode.Id}"));
        Assert.Equal(["Alt"], admin.Cleanup!.RuleNames!);
        Assert.False(admin.Cleanup.KeptByMe);
    }
}
