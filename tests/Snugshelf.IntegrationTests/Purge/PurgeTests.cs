using System.Net;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Snugshelf.Core.Data;
using Snugshelf.Core.Entities;
using Snugshelf.Core.Items;
using Snugshelf.Core.Jobs;
using Snugshelf.Core.Metadata;
using Snugshelf.Core.Security;
using Snugshelf.Data;
using Snugshelf.Data.Items;
using Snugshelf.IntegrationTests.Database;
using Snugshelf.IntegrationTests.Metadata;
using Snugshelf.IntegrationTests.Postgres;
using Snugshelf.LibraryTypes.Video;
using Snugshelf.Server.Api;
using Snugshelf.Server.Libraries;

namespace Snugshelf.IntegrationTests.Purge;

/// <summary>
/// Harte Löschung (D53, D61): <c>item-purge</c>, <c>library-delete</c> und Ordner-Entfernung ohne FK-Fehler auf beiden
/// Providern, Ablehnungen, Audit, Wiederaufnahme beim Start und <c>cancel-delete</c>.
/// </summary>
public sealed class PurgeTests(PostgresFixture postgres)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    /// <summary>Teilnehmer für Tests: lehnt ab oder wirft, wenn gesetzt, und zählt seine Aufrufe.</summary>
    private sealed class ProbeParticipant : IItemPurgeParticipant
    {
        public string Module => "probe";

        public PurgeRefusal? Refusal { get; set; }

        public bool ThrowOnLibraryBatch { get; set; }

        public List<PurgeBatch> Applied { get; } = [];

        public Task<IReadOnlyList<string>> LockKeysAsync(SnugshelfDbContext db, PurgeReason reason, Guid libraryId, CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyList<string>>([]);

        public Task<PurgeRefusal?> CheckAsync(SnugshelfDbContext db, PurgeBatch batch, CancellationToken cancellationToken) => Task.FromResult(Refusal);

        public Task<PurgeCounters> ApplyAsync(SnugshelfDbContext db, PurgeBatch batch, CancellationToken cancellationToken)
        {
            if (ThrowOnLibraryBatch && batch.Reason == PurgeReason.LibraryDelete && batch.ItemIds.Count > 0)
                throw new InvalidOperationException("disk full");
            lock (Applied)
                Applied.Add(batch);
            return Task.FromResult(new PurgeCounters { ["probe.items"] = batch.ItemIds.Count });
        }
    }

    /// <summary>Serie → Staffel → Episode mit allem, was am Item hängt (Bestandteile laut DATA_MODEL „FKs auf Item“).</summary>
    private static async Task<(Item Show, Item Season, Item Episode, string ImagePath)> AddShowTreeAsync(ItemHost host, Guid libraryId, string folder, Guid? folderId, DateTimeOffset? removedAt)
    {
        var show = await host.AddItemAsync(libraryId, VideoKinds.Show, "Show", removedAt: removedAt);
        var season = await host.AddItemAsync(libraryId, VideoKinds.Season, "Season 1", show.Id, index: 1, removedAt: removedAt);
        var episode = await host.AddItemAsync(libraryId, VideoKinds.Episode, "Pilot", season.Id, Path.Combine(folder, Guid.NewGuid().ToString("N") + ".mkv"), 1, folderId, removedAt);
        var relative = $"{show.Id:N}/poster-test";
        var full = Path.Combine(host.Db.Root, "cache", "images", relative);
        Directory.CreateDirectory(Path.GetDirectoryName(full)!);
        await File.WriteAllBytesAsync(full, [1, 2, 3], Ct);
        await using var context = await host.ContextAsync();
        var genre = new Genre { Name = "Drama-" + show.Id.ToString("N")[..6], NameKey = "drama-" + show.Id.ToString("N")[..6] };
        var tag = new Tag { Name = "t", NameKey = "t-" + show.Id.ToString("N")[..6] };
        var person = new Person { Name = "P", NameKey = "p" };
        var collection = new Collection { Name = "C", NameKey = "c" };
        context.AddRange(genre, tag, person, collection);
        foreach (var item in new[] { show, season, episode })
        {
            context.ExternalIds.Add(new ExternalId { ItemId = item.Id, Provider = "tmdb", Value = item.Id.ToString("N")[..8] });
            context.ItemGenres.Add(new ItemGenre { ItemId = item.Id, GenreId = genre.Id });
            context.ItemTags.Add(new ItemTag { ItemId = item.Id, TagId = tag.Id });
            context.Credits.Add(new Credit { ItemId = item.Id, PersonId = person.Id, Kind = CreditKind.Actor });
            context.ItemCollections.Add(new ItemCollection { ItemId = item.Id, CollectionId = collection.Id });
        }
        context.ItemImages.Add(new ItemImage { ItemId = show.Id, Kind = ImageKind.Poster, Path = relative });
        await context.SaveChangesAsync(Ct);
        return (show, season, episode, full);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Item_purge_removes_the_tree_without_fk_errors(DatabaseKind kind)
    {
        var probe = new ProbeParticipant();
        await using var host = await ItemHost.StartAsync(kind, postgres, s => s.AddSingleton<IItemPurgeParticipant>(probe));
        var folder = host.Folder("shows");
        var library = await host.CreateLibraryAsync("Shows", ItemHost.Shows, folder);
        var (show, season, episode, image) = await AddShowTreeAsync(host, library.Id, folder, library.Folders[0].Id, DateTimeOffset.UtcNow);
        var keep = await host.AddItemAsync(library.Id, VideoKinds.Show, "Other");

        var accepted = await host.ReadAsync<JobAccepted>(await host.SendAsync(HttpMethod.Delete, $"/items/{show.Id}?purge=true"), HttpStatusCode.Accepted);
        await host.WaitForJobAsync(accepted.JobId);

        await using var context = await host.ContextAsync();
        Assert.Equal([keep.Id], await context.Items.Select(i => i.Id).ToListAsync(Ct));
        Assert.False(await context.MediaFiles.AnyAsync(Ct));
        Assert.False(await context.ExternalIds.AnyAsync(Ct));
        Assert.False(await context.ItemGenres.AnyAsync(Ct));
        Assert.False(await context.Credits.AnyAsync(Ct));
        Assert.False(await context.ItemImages.AnyAsync(Ct));
        Assert.True(await context.Genres.AnyAsync(Ct));
        Assert.False(File.Exists(image));
        var batch = Assert.Single(probe.Applied);
        Assert.Equal([episode.Id, season.Id, show.Id], batch.ItemIds);
        var audit = await context.SecurityAudits.SingleAsync(a => a.Kind == SecurityAuditKind.ItemPurged, Ct);
        Assert.Equal(host.AdminId, audit.ActorId);
        Assert.Contains("\"probe.items\":3", audit.Detail, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Purge_refusals_have_codes()
    {
        var probe = new ProbeParticipant();
        await using var host = await ItemHost.StartAsync(DatabaseKind.Sqlite, postgres, s => s.AddSingleton<IItemPurgeParticipant>(probe));
        var library = await host.CreateLibraryAsync("Movies", ItemHost.Movies, host.Folder("movies"));
        var present = await host.AddItemAsync(library.Id, VideoKinds.Movie, "Present");
        var removed = await host.AddItemAsync(library.Id, VideoKinds.Movie, "Removed", removedAt: DateTimeOffset.UtcNow);

        Assert.Equal(ItemErrors.PurgeRequired, await ItemHost.CodeAsync(await host.SendAsync(HttpMethod.Delete, $"/items/{removed.Id}")));
        Assert.Equal(ItemErrors.NotRemoved, await ItemHost.CodeAsync(await host.SendAsync(HttpMethod.Delete, $"/items/{present.Id}?purge=true")));
        var missing = await host.SendAsync(HttpMethod.Delete, $"/items/{Guid.CreateVersion7()}?purge=true");
        Assert.Equal(HttpStatusCode.NotFound, missing.StatusCode);
        probe.Refusal = new PurgeRefusal("item.protected", "Locked by an admin.");
        var refused = await host.SendAsync(HttpMethod.Delete, $"/items/{removed.Id}?purge=true");
        Assert.Equal(HttpStatusCode.Conflict, refused.StatusCode);
        Assert.Equal("item.protected", await ItemHost.CodeAsync(refused));
        Assert.Equal(HttpStatusCode.Forbidden, (await host.SendAsync(HttpMethod.Delete, $"/items/{removed.Id}?purge=true", userId: Guid.CreateVersion7())).StatusCode);

        // Im Job erneut geprüft: Reaktiviert ein Scan das Item, während der Job wartet, endet er mit item.not_removed.
        probe.Refusal = null;
        var purger = host.Host.Services.GetRequiredService<IItemPurger>();
        await using (var context = await host.ContextAsync())
            await context.Items.Where(i => i.Id == removed.Id).ExecuteUpdateAsync(s => s.SetProperty(i => i.RemovedAt, (DateTimeOffset?)null), Ct);
        var result = await purger.PurgeItemAsync(removed.Id, host.AdminId, Ct);
        Assert.Equal(ItemErrors.NotRemoved, result.Refusal?.Code);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Library_delete_removes_everything_in_batches(DatabaseKind kind)
    {
        var probe = new ProbeParticipant();
        await using var host = await ItemHost.StartAsync(kind, postgres, s => s.AddSingleton<IItemPurgeParticipant>(probe));
        var folder = host.Folder("shows");
        var library = await host.CreateLibraryAsync("Shows", ItemHost.Shows, folder);
        var other = await host.CreateLibraryAsync("Other", ItemHost.Movies, host.Folder("other"));
        var (_, _, _, image) = await AddShowTreeAsync(host, library.Id, folder, library.Folders[0].Id, removedAt: null);
        var survivor = await host.AddItemAsync(other.Id, VideoKinds.Movie, "Survivor");
        await using (var context = await host.ContextAsync())
        {
            // Mehr Items als ein Batch: Kinder müssen über Batch-Grenzen hinweg vor ihren Eltern fallen.
            var now = DateTimeOffset.UtcNow;
            var shows = Enumerable.Range(0, 3).Select(i => new Item { LibraryId = library.Id, Kind = VideoKinds.Show, Title = $"S{i}", SortTitle = $"S{i}", AddedAt = now, UpdatedAt = now }).ToList();
            context.Items.AddRange(shows);
            foreach (var s in shows)
            {
                for (var e = 0; e < 200; e++)
                    context.Items.Add(new Item { LibraryId = library.Id, ParentId = s.Id, Kind = VideoKinds.Season, Title = $"E{e}", SortTitle = $"E{e}", AddedAt = now, UpdatedAt = now });
            }
            await context.SaveChangesAsync(Ct);
        }
        var user = await host.AddUserAsync();
        await host.SendAsync(HttpMethod.Put, $"/users/{user}/libraries", new { libraryIds = new[] { library.Id } });

        var accepted = await host.ReadAsync<JobAccepted>(await host.SendAsync(HttpMethod.Delete, $"/libraries/{library.Id}"), HttpStatusCode.Accepted);
        await host.WaitForJobAsync(accepted.JobId);

        await using var check = await host.ContextAsync();
        Assert.False(await check.Libraries.AnyAsync(l => l.Id == library.Id, Ct));
        Assert.Equal([survivor.Id], await check.Items.Select(i => i.Id).ToListAsync(Ct));
        Assert.False(await check.LibraryFolders.AnyAsync(f => f.LibraryId == library.Id, Ct));
        Assert.False(await check.UserLibraryAccess.AnyAsync(Ct));
        Assert.False(await check.MediaFiles.AnyAsync(Ct));
        Assert.False(File.Exists(image));
        Assert.True(probe.Applied.Count >= 3);
        Assert.True(probe.Applied[^1].IsFinal);
        Assert.Empty(probe.Applied[^1].ItemIds);
        Assert.All(probe.Applied, b => Assert.True(b.ItemIds.Count <= ItemPurger.LibraryBatchSize));
        Assert.Equal(603 + 3, probe.Applied.Sum(b => b.ItemIds.Count));
        var audit = await check.SecurityAudits.SingleAsync(a => a.Kind == SecurityAuditKind.LibraryDeleted, Ct);
        Assert.Contains("\"items\":606", audit.Detail, StringComparison.Ordinal);
        Assert.Equal(1d, (await check.Jobs.SingleAsync(j => j.Id == accepted.JobId, Ct)).Progress);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Folder_remove_keeps_items_with_all_their_parts(DatabaseKind kind)
    {
        var probe = new ProbeParticipant();
        await using var host = await ItemHost.StartAsync(kind, postgres, s => s.AddSingleton<IItemPurgeParticipant>(probe));
        var keep = host.Folder("keep");
        var drop = host.Folder("drop");
        var response = await host.SendAsync(HttpMethod.Post, "/libraries", new { name = "Shows", type = ItemHost.Shows, folders = new[] { keep, drop } });
        var library = await host.ReadAsync<LibraryView>(response, HttpStatusCode.Created);
        var dropId = library.Folders.Single(f => f.Path == drop).Id;
        var (show, _, episode, image) = await AddShowTreeAsync(host, library.Id, drop, dropId, removedAt: null);

        var update = await host.SendAsync(HttpMethod.Put, $"/libraries/{library.Id}", new { name = "Shows", folders = new[] { keep } });

        Assert.Equal(HttpStatusCode.OK, update.StatusCode);
        await using var check = await host.ContextAsync();
        Assert.Equal(3, await check.Items.CountAsync(Ct));
        Assert.Equal(3, await check.ExternalIds.CountAsync(Ct));
        Assert.Equal(3, await check.Credits.CountAsync(Ct));
        Assert.True(await check.ItemImages.AnyAsync(i => i.ItemId == show.Id, Ct));
        var file = await check.MediaFiles.SingleAsync(Ct);
        Assert.NotNull(file.MissingSince);
        Assert.Null(file.LibraryFolderId);
        Assert.True(File.Exists(image));
        var batch = Assert.Single(probe.Applied);
        Assert.Equal((PurgeReason.FolderRemove, dropId), (batch.Reason, batch.LibraryFolderId!.Value));
        Assert.NotEqual(Guid.Empty, episode.Id);
    }

    [Fact]
    public async Task Library_delete_route_checks_and_blocks_writes()
    {
        var probe = new ProbeParticipant { Refusal = new PurgeRefusal("item.in_use", "A session is open.") };
        await using var host = await ItemHost.StartAsync(DatabaseKind.Sqlite, postgres, s => s.AddSingleton<IItemPurgeParticipant>(probe));
        var folder = host.Folder("movies");
        var library = await host.CreateLibraryAsync("Movies", ItemHost.Movies, folder);
        var movie = await host.AddItemAsync(library.Id, VideoKinds.Movie, "M");

        var refused = await host.SendAsync(HttpMethod.Delete, $"/libraries/{library.Id}");
        Assert.Equal(HttpStatusCode.Conflict, refused.StatusCode);
        Assert.Equal("item.in_use", await ItemHost.CodeAsync(refused));
        Assert.Equal(HttpStatusCode.NotFound, (await host.SendAsync(HttpMethod.Delete, $"/libraries/{Guid.CreateVersion7()}")).StatusCode);
        Assert.Equal(LibraryService.NotDeletingCode, await ItemHost.CodeAsync(await host.SendAsync(HttpMethod.Post, $"/libraries/{library.Id}/cancel-delete")));

        // DeletingAt gesetzt, Job wartet (Scheduler sieht ihn gleich): Schreiben auf Items der Bibliothek → library.deleting.
        await using (var context = await host.ContextAsync())
        {
            await context.Libraries.Where(l => l.Id == library.Id).ExecuteUpdateAsync(s => s.SetProperty(l => l.DeletingAt, DateTimeOffset.UtcNow), Ct);
            context.Jobs.Add(new Job { Kind = JobKinds.LibraryDelete, State = JobState.Running, TargetType = JobTargetTypes.Library, TargetId = library.Id, CreatedAt = DateTimeOffset.UtcNow });
            await context.SaveChangesAsync(Ct);
        }
        Assert.Equal(LibraryService.DeletingCode, await ItemHost.CodeAsync(await host.SendAsync(HttpMethod.Delete, $"/libraries/{library.Id}")));
        Assert.Equal(LibraryService.DeletingCode, await ItemHost.CodeAsync(await host.SendAsync(HttpMethod.Post, $"/libraries/{library.Id}/cancel-delete")));
        Assert.Equal(LibraryService.DeletingCode, await ItemHost.CodeAsync(await host.SendAsync(HttpMethod.Post, $"/items/{movie.Id}/refresh")));
        Assert.Equal(LibraryService.DeletingCode, await ItemHost.CodeAsync(await host.SendAsync(HttpMethod.Patch, $"/items/{movie.Id}", new { title = "X" })));
        Assert.Equal(LibraryService.DeletingCode, await ItemHost.CodeAsync(await host.SendAsync(HttpMethod.Post, $"/items/{movie.Id}/match", new { provider = "tmdb", value = "1" })));
    }

    [Fact]
    public async Task Cancel_delete_brings_the_library_back_and_queues_a_scan()
    {
        await using var host = await ItemHost.StartAsync(DatabaseKind.Sqlite, postgres);
        var library = await host.CreateLibraryAsync("Movies", ItemHost.Movies, host.Folder("movies"));
        await using (var context = await host.ContextAsync())
        {
            await context.Libraries.Where(l => l.Id == library.Id).ExecuteUpdateAsync(s => s.SetProperty(l => l.DeletingAt, DateTimeOffset.UtcNow), Ct);
            context.Jobs.Add(new Job { Kind = JobKinds.LibraryDelete, State = JobState.Failed, Error = LibraryDeleteJobHandler.FailedCode, TargetType = JobTargetTypes.Library, TargetId = library.Id, CreatedAt = DateTimeOffset.UtcNow });
            await context.SaveChangesAsync(Ct);
        }

        var view = await host.ReadAsync<LibraryView>(await host.SendAsync(HttpMethod.Post, $"/libraries/{library.Id}/cancel-delete"));

        Assert.Null(view.DeletingAt);
        await using var check = await host.ContextAsync();
        Assert.Null((await check.Libraries.SingleAsync(l => l.Id == library.Id, Ct)).DeletingAt);
        var scan = await check.Jobs.SingleAsync(j => j.Kind == JobKinds.Scan, Ct);
        Assert.Equal(library.Id, scan.TargetId);
        Assert.Contains(ScanTriggers.CancelDelete, scan.Parameters, StringComparison.Ordinal);
        var audit = await check.SecurityAudits.SingleAsync(a => a.Kind == SecurityAuditKind.LibraryDeleteCancelled, Ct);
        Assert.Equal(host.AdminId, audit.ActorId);
    }

    [Fact]
    public async Task Failed_batch_raises_a_notice_and_keeps_deleting_at()
    {
        var probe = new ProbeParticipant { ThrowOnLibraryBatch = true };
        await using var host = await ItemHost.StartAsync(DatabaseKind.Sqlite, postgres, s => s.AddSingleton<IItemPurgeParticipant>(probe));
        var library = await host.CreateLibraryAsync("Movies", ItemHost.Movies, host.Folder("movies"));
        await host.AddItemAsync(library.Id, VideoKinds.Movie, "M");

        var accepted = await host.ReadAsync<JobAccepted>(await host.SendAsync(HttpMethod.Delete, $"/libraries/{library.Id}"), HttpStatusCode.Accepted);
        var job = await host.WaitForJobAsync(accepted.JobId, JobState.Failed);

        Assert.Equal(LibraryDeleteJobHandler.FailedCode, job.Error);
        await using var check = await host.ContextAsync();
        Assert.NotNull((await check.Libraries.SingleAsync(l => l.Id == library.Id, Ct)).DeletingAt);
        Assert.Equal(1, await check.Items.CountAsync(Ct));
        var notice = await check.AdminNotices.SingleAsync(n => n.Code == LibraryDeleteJobHandler.FailedCode, Ct);
        Assert.Equal(library.Id.ToString(), notice.Scope);

        // Erneutes DELETE setzt fort (ohne zweites LibraryDeleted).
        probe.ThrowOnLibraryBatch = false;
        var again = await host.ReadAsync<JobAccepted>(await host.SendAsync(HttpMethod.Delete, $"/libraries/{library.Id}"), HttpStatusCode.Accepted);
        await host.WaitForJobAsync(again.JobId);
        await using var after = await host.ContextAsync();
        Assert.False(await after.Libraries.AnyAsync(Ct));
        Assert.Equal(1, await after.SecurityAudits.CountAsync(a => a.Kind == SecurityAuditKind.LibraryDeleted, Ct));
    }

    [Theory]
    [InlineData(null, null, true)]
    [InlineData(JobState.Interrupted, "jobs.restarted", true)]
    [InlineData(JobState.Interrupted, "jobs.shutdown", true)]
    [InlineData(JobState.Interrupted, "db.restored", false)]
    [InlineData(JobState.Failed, LibraryDeleteJobHandler.FailedCode, false)]
    public async Task Start_resumes_library_delete_unless_failed_or_restored(JobState? lastState, string? lastError, bool resumed)
    {
        using var db = await TestDatabase.CreateAsync(DatabaseKind.Sqlite, postgres, Ct);
        Guid libraryId;
        await using (var first = await ItemHost.StartHostAsync(db))
        {
            var contexts = first.Services.GetRequiredService<IDbContextFactory<SnugshelfDbContext>>();
            await using var context = await contexts.CreateDbContextAsync(Ct);
            var library = new Library { Name = "L", Type = ItemHost.Movies, CreatedAt = DateTimeOffset.UtcNow, DeletingAt = DateTimeOffset.UtcNow };
            context.Libraries.Add(library);
            if (lastState is { } state)
                context.Jobs.Add(new Job { Kind = JobKinds.LibraryDelete, State = state, Error = lastError, TargetType = JobTargetTypes.Library, TargetId = library.Id, CreatedAt = DateTimeOffset.UtcNow });
            await context.SaveChangesAsync(Ct);
            libraryId = library.Id;
        }

        await using var second = await ItemHost.StartHostAsync(db);
        var factory = second.Services.GetRequiredService<IDbContextFactory<SnugshelfDbContext>>();
        var deadline = DateTime.UtcNow + ItemHost.Wait;
        while (true)
        {
            await using var check = await factory.CreateDbContextAsync(Ct);
            var gone = !await check.Libraries.AnyAsync(l => l.Id == libraryId, Ct);
            if (resumed && gone)
            {
                Assert.True(await check.AdminNotices.AnyAsync(n => n.Code == LibraryDeleteRecovery.ResumedCode, Ct));
                return;
            }
            if (!resumed)
            {
                // Der Scheduler hat seine Wiederaufnahmen schon hinter sich, sobald ein neuer Job laufen könnte: kurz warten, dann prüfen.
                await Task.Delay(500, Ct);
                await using var later = await factory.CreateDbContextAsync(Ct);
                Assert.True(await later.Libraries.AnyAsync(l => l.Id == libraryId, Ct));
                Assert.Equal(lastState is null ? 0 : 1, await later.Jobs.CountAsync(j => j.Kind == JobKinds.LibraryDelete, Ct));
                return;
            }
            if (DateTime.UtcNow > deadline)
                Assert.Fail("library-delete was not resumed\n" + second.Messages);
            await Task.Delay(20, Ct);
        }
    }
}
