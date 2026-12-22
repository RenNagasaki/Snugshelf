using System.Data.Common;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Snugshelf.Core.Cleanup;
using Snugshelf.Core.Data;
using Snugshelf.Core.Entities;
using Snugshelf.IntegrationTests.Database;
using Snugshelf.IntegrationTests.Postgres;
using Snugshelf.LibraryTypes.Video;

namespace Snugshelf.IntegrationTests.Cleanup;

/// <summary>
/// Migration <c>ArrRequestTargets</c> (D145): before <c>Library.ArrInstanceId</c> goes, every deleted file of an unfinished
/// <c>DeleteViaArr</c> candidate gets the library's old instance as <c>instanceId</c>, in order. Finished candidates, other
/// actions and rows that would outgrow the column stay as they are. Both providers.
/// </summary>
public sealed class ArrOwnershipUpgradeTests(PostgresFixture postgres)
{
    private const string Migration = "_ArrRequestTargets";

    private static readonly DateTimeOffset T0 = new(2026, 12, 7, 12, 0, 0, TimeSpan.Zero);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static Item NewMovie(Guid libraryId, string title) => new()
    {
        LibraryId = libraryId, Kind = VideoKinds.Movie, Title = title, SortTitle = title, AddedAt = T0, CreatedAt = T0, UpdatedAt = T0,
    };

    private static CleanupCandidate NewCandidate(Item item, CleanupAction action, CleanupCandidateState state, string filesDeleted) => new()
    {
        ItemId = item.Id, LibraryId = item.LibraryId, Action = action, State = state, Step = CleanupStep.FilesDeleting,
        FilesDeleted = filesDeleted, DeleteAt = T0, CreatedAt = T0, ChangedAt = T0,
    };

    private static string Files(params (Guid MediaFile, int ArrFile, string Path)[] files) =>
        JsonSerializer.Serialize(files.Select(f => new OldFile(f.MediaFile, f.Path, 1000, f.ArrFile)), CleanupConditions.Json);

    private static List<OldFile> Read(string json) => JsonSerializer.Deserialize<List<OldFile>>(json, CleanupConditions.Json)!;

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Unfinished_arr_deletions_get_the_old_instance_per_file_in_order(DatabaseKind kind)
    {
        using var database = await TestDatabase.CreateEmptyAsync(kind, postgres, Ct);
        var contexts = database.CreateContexts();
        var radarr = Guid.CreateVersion7();
        var linked = new Library { Name = "Movies", Type = "movies", CreatedAt = T0 };
        var unlinked = new Library { Name = "Other", Type = "movies", CreatedAt = T0 };
        var movies = Enumerable.Range(0, 6).Select(i => NewMovie(i == 4 ? unlinked.Id : linked.Id, $"Movie {i}")).ToList();
        var (first, second, third) = (Guid.CreateVersion7(), Guid.CreateVersion7(), Guid.CreateVersion7());
        var ordered = Files((third, 3, "/m/c.mkv"), (first, 1, "/m/a.mkv"), (second, 2, "/m/b.mkv"));
        var single = Files((first, 9, "/m/x.mkv"));
        var longPath = "/m/" + new string('p', CleanupCandidate.MaxFilesDeletedLength - 120) + ".mkv";
        var overLong = Files((first, 7, longPath));
        Assert.True(overLong.Length <= CleanupCandidate.MaxFilesDeletedLength);
        Assert.True(overLong.Length + 60 > CleanupCandidate.MaxFilesDeletedLength);
        var executing = NewCandidate(movies[0], CleanupAction.DeleteViaManager, CleanupCandidateState.Executing, ordered);
        var failed = NewCandidate(movies[1], CleanupAction.DeleteViaManager, CleanupCandidateState.Failed, single);
        var deleted = NewCandidate(movies[2], CleanupAction.DeleteViaManager, CleanupCandidateState.Deleted, single);
        var trash = NewCandidate(movies[3], CleanupAction.MoveToTrash, CleanupCandidateState.Executing, single);
        var noLink = NewCandidate(movies[4], CleanupAction.DeleteViaManager, CleanupCandidateState.Executing, single);
        var tooLong = NewCandidate(movies[5], CleanupAction.DeleteViaManager, CleanupCandidateState.Executing, overLong);

        await using (var db = contexts.CreateDbContext())
        {
            var migrations = db.Database.GetMigrations().ToList();
            var before = migrations[migrations.FindIndex(m => m.EndsWith(Migration, StringComparison.Ordinal)) - 1];
            Assert.EndsWith("_AddChannelAudioPins", before, StringComparison.Ordinal);
            await db.GetService<IMigrator>().MigrateAsync(before, cancellationToken: Ct);

            // Tables no later migration changed go through the model; the library link, Item and the instance need the old
            // column set (NeutralCoreTables replaced ArrInstance).
            await OldSchemaRows.InsertAsync(db, kind, "ArrInstance", new Dictionary<string, object>
            {
                ["Id"] = radarr, ["Kind"] = "Radarr", ["Name"] = "Radarr", ["BaseUrl"] = "http://radarr:7878", ["ApiKeyEncrypted"] = "x",
                ["PathMappings"] = "[]", ["RemoveEntryAfterDelete"] = false, ["CreatedAt"] = T0, ["Version"] = 0L,
            }, Ct);
            db.Libraries.AddRange(linked, unlinked);
            await db.SaveChangesAsync(Ct);
            await OldSchemaRows.InsertAsync(db, kind, movies, Ct);
            db.CleanupCandidates.AddRange(executing, failed, deleted, trash, noLink, tooLong);
            await db.SaveChangesAsync(Ct);
            await db.Database.ExecuteSqlRawAsync("""UPDATE "Library" SET "ArrInstanceId" = {0} WHERE "Id" = {1}""", [radarr, linked.Id], Ct);

            // Up to this migration only: ManagerEntryKeys renames the keys afterwards (its own tests).
            await db.GetService<IMigrator>().MigrateAsync(migrations.Single(m => m.EndsWith(Migration, StringComparison.Ordinal)), cancellationToken: Ct);
        }

        await using var check = contexts.CreateDbContext();
        var stored = await check.CleanupCandidates.AsNoTracking().ToDictionaryAsync(c => c.Id, c => c.FilesDeleted, Ct);
        Assert.Equal(
            [new OldFile(third, "/m/c.mkv", 1000, 3, radarr), new OldFile(first, "/m/a.mkv", 1000, 1, radarr),
                new OldFile(second, "/m/b.mkv", 1000, 2, radarr)],
            Read(stored[executing.Id]));
        Assert.Equal([new OldFile(first, "/m/x.mkv", 1000, 9, radarr)], Read(stored[failed.Id]));
        Assert.Equal(single, stored[deleted.Id]);
        Assert.Equal(single, stored[trash.Id]);
        Assert.Equal(single, stored[noLink.Id]);
        Assert.Equal(overLong, stored[tooLong.Id]);
        Assert.Null(Assert.Single(Read(stored[tooLong.Id])).InstanceId);
    }

    /// <summary>A <c>FilesDeleted</c> element as this migration wrote it, before <c>ManagerEntryKeys</c>.</summary>
    private sealed record OldFile(Guid MediaFileId, string Path, long Size, int? ArrFileId = null, Guid? InstanceId = null);

    [Fact]
    public async Task The_bundled_sqlite_orders_json_group_array()
    {
        using var database = await TestDatabase.CreateEmptyAsync(DatabaseKind.Sqlite, postgres, Ct);
        await using var db = database.CreateContexts().CreateDbContext();
        var connection = db.Database.GetDbConnection();
        await connection.OpenAsync(Ct);
        await using DbCommand command = connection.CreateCommand();
        command.CommandText = "SELECT sqlite_version()";
        var version = Version.Parse((string)(await command.ExecuteScalarAsync(Ct))!);
        Assert.True(version >= new Version(3, 44), $"The migration ArrRequestTargets needs SQLite 3.44 or newer, bundled is {version}.");
    }
}
