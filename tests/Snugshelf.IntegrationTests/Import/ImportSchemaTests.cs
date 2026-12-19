using System.Net;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Snugshelf.Core.Data;
using Snugshelf.Core.Entities;
using Snugshelf.Core.Items;
using Snugshelf.Data;
using Snugshelf.Data.History;
using Snugshelf.Data.Items;
using Snugshelf.IntegrationTests.Database;
using Snugshelf.IntegrationTests.Metadata;
using Snugshelf.IntegrationTests.Postgres;
using Snugshelf.LibraryTypes.Video;

namespace Snugshelf.IntegrationTests.Import;

/// <summary>
/// Schema des Imports (M3.5 Welle 0) auf beiden Providern: Dedupe der Import-Events (D28, D90), CHECKs (D31, D47),
/// harte Löschung und <c>library-delete</c> ohne FK-Fehler (D53), Zusammenführen (D67), Löschen eines Users (D37, §7),
/// Neuaufbau von <c>PlayCount</c> mit Offsets (D31, D91).
/// </summary>
public sealed class ImportSchemaTests(PostgresFixture postgres)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static readonly DateTimeOffset T0 = ImportHarness.T0;

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Same_import_play_twice_is_rejected_but_two_users_get_two_events(DatabaseKind kind)
    {
        await using var s = await ImportHarness.StartAsync(kind, postgres);
        var host = s.Host;
        var movie = await host.AddItemAsync(s.LibraryId, VideoKinds.Movie, "Film", file: Path.Combine(s.Folder, "a.mkv"));
        var a = await host.AddUserAsync();
        var b = await host.AddUserAsync();
        await using (var db = await host.ContextAsync())
        {
            db.PlayEvents.Add(s.ImportEvent(a, movie.Id, "k", 1));
            db.PlayEvents.Add(s.ImportEvent(b, movie.Id, "k", 1));
            await db.SaveChangesAsync(Ct);
        }

        await using var again = await host.ContextAsync();
        again.PlayEvents.Add(s.ImportEvent(a, movie.Id, "k", 1));
        await Assert.ThrowsAsync<DbUpdateException>(() => again.SaveChangesAsync(Ct));
        await using var check = await host.ContextAsync();
        Assert.Equal(2, await check.PlayEvents.CountAsync(Ct));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Check_constraints_guard_parked_events_and_matched_source_items(DatabaseKind kind)
    {
        await using var s = await ImportHarness.StartAsync(kind, postgres);
        var host = s.Host;
        var user = await host.AddUserAsync();

        await using (var db = await host.ContextAsync())
        {
            db.PlayEvents.Add(new PlayEvent { UserId = user, ItemId = null, PlayedAt = T0, Origin = PlayOrigin.Manual });
            await Assert.ThrowsAsync<DbUpdateException>(() => db.SaveChangesAsync(Ct));
        }
        await using (var db = await host.ContextAsync())
        {
            var noKey = s.ImportEvent(user, null, "k", 2);
            noKey.SourceKey = null;
            db.PlayEvents.Add(noKey);
            await Assert.ThrowsAsync<DbUpdateException>(() => db.SaveChangesAsync(Ct));
        }
        await using (var db = await host.ContextAsync())
        {
            var matchedWithoutItem = s.SourceItem("x", null);
            matchedWithoutItem.Status = ImportMatchStatus.Matched;
            db.ImportSourceItems.Add(matchedWithoutItem);
            await Assert.ThrowsAsync<DbUpdateException>(() => db.SaveChangesAsync(Ct));
        }
        await using (var db = await host.ContextAsync())
        {
            db.PlayEvents.Add(s.ImportEvent(user, null, "k", 3));
            await db.SaveChangesAsync(Ct);
            Assert.Equal(1, await db.PlayEvents.CountAsync(e => e.ItemId == null, Ct));
        }
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Item_purge_parks_import_events_and_unmatches_source_items(DatabaseKind kind)
    {
        await using var s = await ImportHarness.StartAsync(kind, postgres);
        var host = s.Host;
        var user = await host.AddUserAsync();
        var movie = await host.AddItemAsync(s.LibraryId, VideoKinds.Movie, "Gone", file: Path.Combine(s.Folder, "gone.mkv"), removedAt: T0);
        var sourceItem = await s.AddImportedAsync(user, movie.Id, "603", events: 2, offset: 3);
        await using (var db = await host.ContextAsync())
        {
            await db.ImportSourceItems.Where(i => i.Id == sourceItem.Id)
                .ExecuteUpdateAsync(u => u.SetProperty(i => i.MatchedBy, ImportMatchedBy.Manual), Ct);
            db.PlayEvents.Add(new PlayEvent { UserId = user, ItemId = movie.Id, PlayedAt = T0, Origin = PlayOrigin.Manual });
            await db.SaveChangesAsync(Ct);
        }

        var result = await host.Host.Services.GetRequiredService<IItemPurger>().PurgeItemAsync(movie.Id, host.AdminId, Ct);

        Assert.True(result.Succeeded, result.Refusal?.Code);
        Assert.Equal(2, result.Counters["import.parkedEvents"]);
        Assert.Equal(1, result.Counters["import.sourceItems"]);
        await using var check = await host.ContextAsync();
        var events = await check.PlayEvents.ToListAsync(Ct);
        Assert.Equal(2, events.Count);
        Assert.All(events, e => Assert.Null(e.ItemId));
        var parked = await check.ImportSourceItems.SingleAsync(Ct);
        Assert.Equal(ImportMatchStatus.Unmatched, parked.Status);
        Assert.Equal(ImportMatchedBy.Auto, parked.MatchedBy);
        Assert.Null(parked.ItemId);
        var record = await check.ImportRecords.SingleAsync(Ct);
        Assert.Equal(0, record.ImportedPlayOffset);
        Assert.Null(record.Hash);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Library_delete_removes_source_items_records_and_import_events(DatabaseKind kind)
    {
        await using var s = await ImportHarness.StartAsync(kind, postgres);
        var host = s.Host;
        var user = await host.AddUserAsync();
        var movie = await host.AddItemAsync(s.LibraryId, VideoKinds.Movie, "Film", file: Path.Combine(s.Folder, "a.mkv"));
        await s.AddImportedAsync(user, movie.Id, "603", events: 2, offset: 1);
        await s.AddImportedAsync(user, null, "999", events: 1, offset: 0, firstEvent: 10);
        await using (var db = await host.ContextAsync())
            await db.Libraries.Where(l => l.Id == s.LibraryId).ExecuteUpdateAsync(u => u.SetProperty(l => l.DeletingAt, T0), Ct);

        var result = await host.Host.Services.GetRequiredService<IItemPurger>().DeleteLibraryAsync(s.LibraryId, _ => { }, Ct);

        Assert.True(result.Succeeded, result.Refusal?.Code);
        await using var check = await host.ContextAsync();
        Assert.False(await check.Libraries.AnyAsync(l => l.Id == s.LibraryId, Ct));
        Assert.False(await check.PlayEvents.AnyAsync(Ct));
        Assert.False(await check.ImportSourceItems.AnyAsync(Ct));
        Assert.False(await check.ImportRecords.AnyAsync(Ct));
        Assert.False(await check.ImportSourceItemKeys.AnyAsync(Ct));
        Assert.False(await check.ImportSourceLibraries.AnyAsync(Ct));
        Assert.True(await check.ImportSources.AnyAsync(Ct));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Purge_takes_the_lock_of_every_source_mapped_to_the_library(DatabaseKind kind)
    {
        await using var s = await ImportHarness.StartAsync(kind, postgres);
        var host = s.Host;
        var participant = host.Host.Services.GetServices<IItemPurgeParticipant>().Single(p => p.Module == "import");
        await using var db = await host.ContextAsync();

        var keys = await participant.LockKeysAsync(db, PurgeReason.ItemPurge, s.LibraryId, Ct);

        Assert.Equal([JobLockKeys.ImportSource(s.SourceId)], keys);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Merge_moves_source_items_clears_hashes_and_counts_offsets_at_the_target(DatabaseKind kind)
    {
        await using var s = await ImportHarness.StartAsync(kind, postgres);
        var host = s.Host;
        var user = await host.AddUserAsync();
        var target = await host.AddItemAsync(s.LibraryId, VideoKinds.Movie, "Film", file: Path.Combine(s.Folder, "a.mkv"));
        var source = await host.AddItemAsync(s.LibraryId, VideoKinds.Movie, "Film", file: Path.Combine(s.Folder, "b.mkv"));
        await s.AddImportedAsync(user, source.Id, "603", events: 2, offset: 3);

        var participants = host.Host.Services.GetServices<IItemMergeParticipant>().ToList();
        var merge = new ItemMerge(s.LibraryId, [new ItemMergePair(source.Id, target.Id)], []);
        await using (var db = await host.ContextAsync())
        {
            var locks = new List<string>();
            foreach (var participant in participants)
                locks.AddRange(await participant.LockKeysAsync(db, merge, Ct));
            Assert.Contains(JobLockKeys.ImportSource(s.SourceId), locks);
            await using var transaction = await db.Database.BeginTransactionAsync(Ct);
            foreach (var participant in participants)
                await participant.ApplyAsync(db, merge, Ct);
            await db.SaveChangesAsync(Ct);
            await db.Items.Where(i => i.Id == source.Id).ExecuteDeleteAsync(Ct);
            await transaction.CommitAsync(Ct);
        }

        await using var check = await host.ContextAsync();
        var moved = await check.ImportSourceItems.SingleAsync(Ct);
        Assert.Equal(target.Id, moved.ItemId);
        Assert.Null((await check.ImportRecords.SingleAsync(Ct)).Hash);
        Assert.Equal(2, await check.PlayEvents.CountAsync(e => e.ItemId == target.Id, Ct));
        var state = await check.UserItemStates.SingleAsync(st => st.ItemId == target.Id, Ct);
        Assert.Equal(5, state.PlayCount);
        Assert.Equal(T0.AddDays(50), state.LastPlayedAt);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Rebuild_adds_offsets_of_effective_records_only(DatabaseKind kind)
    {
        await using var s = await ImportHarness.StartAsync(kind, postgres);
        var host = s.Host;
        var user = await host.AddUserAsync();
        var movie = await host.AddItemAsync(s.LibraryId, VideoKinds.Movie, "Film", file: Path.Combine(s.Folder, "a.mkv"));
        // D31: zwei Quell-Items (1080p, 4K) auf ein Item, viewCount 5 und 2, Historie 1 und 2 → 7.
        await s.AddImportedAsync(user, movie.Id, "1:plex://a", events: 1, offset: 4);
        await s.AddImportedAsync(user, movie.Id, "2:plex://a", events: 2, offset: 0, firstEvent: 5);
        // D91: ein nicht mehr gefundenes Quell-Item zählt ohne Offset, seine Events bleiben.
        var missing = await s.AddImportedAsync(user, movie.Id, "1:plex://old", events: 1, offset: 9, firstEvent: 20);
        // Geparkt: zählt nirgends.
        await s.AddImportedAsync(user, null, "1:plex://none", events: 3, offset: 0, firstEvent: 30);
        await using (var db = await host.ContextAsync())
        {
            await db.ImportSourceItems.Where(i => i.Id == missing.Id).ExecuteUpdateAsync(u => u.SetProperty(i => i.MissingSince, T0), Ct);
            await host.Host.Services.GetRequiredService<IPlayCountRebuilder>().RebuildAsync(db, null, [movie.Id], Ct);
            await db.SaveChangesAsync(Ct);
        }

        await using var check = await host.ContextAsync();
        var state = await check.UserItemStates.SingleAsync(Ct);
        Assert.Equal(1 + 4 + 2 + 1, state.PlayCount);
        Assert.Equal(T0.AddDays(50), state.LastPlayedAt);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Deleting_a_user_drops_records_unmaps_accounts_deletes_parked_and_suffixes_import_keys(DatabaseKind kind)
    {
        await using var s = await ImportHarness.StartAsync(kind, postgres);
        var host = s.Host;
        var movie = await host.AddItemAsync(s.LibraryId, VideoKinds.Movie, "Film", file: Path.Combine(s.Folder, "a.mkv"));
        var first = await host.AddUserAsync();
        var second = await host.AddUserAsync();
        await s.AddImportedAsync(first, movie.Id, "603", events: 1, offset: 0);
        await s.AddImportedAsync(first, null, "999", events: 1, offset: 0, firstEvent: 10);
        // Derselbe Eintrag der Quelle bei einem zweiten User (Account später neu zugeordnet).
        await using (var db = await host.ContextAsync())
        {
            db.PlayEvents.Add(s.ImportEvent(second, movie.Id, "603", 0));
            await db.SaveChangesAsync(Ct);
        }

        Assert.Equal(HttpStatusCode.NoContent, (await host.SendAsync(HttpMethod.Delete, $"/users/{first}?purgeHistory=false")).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await host.SendAsync(HttpMethod.Delete, $"/users/{second}?purgeHistory=false")).StatusCode);

        await using var check = await host.ContextAsync();
        Assert.False(await check.ImportRecords.AnyAsync(Ct));
        Assert.All(await check.ImportAccountMaps.ToListAsync(Ct), m => Assert.Null(m.UserId));
        var events = await check.PlayEvents.ToListAsync(Ct);
        Assert.Equal(2, events.Count);
        Assert.All(events, e =>
        {
            Assert.Equal(SystemUsers.DeletedId, e.UserId);
            Assert.NotNull(e.ItemId);
            Assert.Contains('#', e.SourceKey!);
        });
        Assert.NotEqual(events[0].SourceKey, events[1].SourceKey);
    }
}
