using System.Data.Common;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Snugshelf.Core.Catalogue;
using Snugshelf.Core.Cleanup;
using Snugshelf.Core.Data;
using Snugshelf.Core.Entities;
using Snugshelf.Core.Libraries;
using Snugshelf.Data;
using Snugshelf.IntegrationTests.Arr;
using Snugshelf.IntegrationTests.Database;
using Snugshelf.IntegrationTests.Postgres;
using Snugshelf.Integrations.Arr;
using Snugshelf.LibraryTypes.Video;

namespace Snugshelf.IntegrationTests.Migrations;

/// <summary>
/// Migration <c>ManagerEntryKeys</c> (decisions 3, 6 and 14 of contract 1.5.0) on both providers: every
/// <c>FilesDeleted</c> element with an old name gets <c>fileKey</c>, <c>serviceId</c> and <c>entryKey</c> with the keys as
/// text and the element order kept (on Postgres also the key order and spacing), existing services get both points and
/// the failure code holds 200 characters; <c>Down</c> restores the old names and numbers and refuses, before any change,
/// every row the old columns cannot hold.
/// </summary>
public sealed class ManagerEntryKeysMigrationTests(PostgresFixture postgres)
{
    private const string Migration = "_ManagerEntryKeys";

    private static readonly DateTimeOffset T0 = new(2026, 12, 21, 8, 0, 0, TimeSpan.Zero);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static string LastMigrationOf(SnugshelfDbContext db) =>
        db.Database.GetMigrations().Single(m => m.EndsWith(Migration, StringComparison.Ordinal));

    private static string OldFiles(params OldFile[] files) => JsonSerializer.Serialize(files, CleanupConditions.Json);

    private static void AssertJson(string expected, string actual) =>
        Assert.True(JsonNode.DeepEquals(JsonNode.Parse(expected), JsonNode.Parse(actual)), $"expected {expected}, stored {actual}");

    private static void AssertStored(DatabaseKind kind, string expected, string actual)
    {
        if (kind == DatabaseKind.Postgres)
            Assert.Equal(expected, actual);
        else
            AssertJson(expected, actual);
    }

    private static Item NewItem(Guid library, string title) => new()
    {
        LibraryId = library, Kind = VideoKinds.Movie, Title = title, SortTitle = title, AddedAt = T0, CreatedAt = T0, UpdatedAt = T0,
    };

    private static CleanupCandidate NewCandidate(Item item, CleanupAction action, string filesDeleted) => new()
    {
        ItemId = item.Id, LibraryId = item.LibraryId, Action = action, State = CleanupCandidateState.Executing, Step = CleanupStep.FilesDeleting,
        FilesDeleted = filesDeleted, DeleteAt = T0, CreatedAt = T0, ChangedAt = T0,
    };

    private static async Task<Dictionary<Guid, string>> FilesAsync(SnugshelfDbContextFactory contexts)
    {
        await using var db = contexts.CreateDbContext();
        return await db.CleanupCandidates.AsNoTracking().ToDictionaryAsync(c => c.Id, c => c.FilesDeleted, Ct);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Up_renames_the_keys_in_order_and_backfills_the_points_and_Down_restores_the_old_names(DatabaseKind kind)
    {
        using var database = await TestDatabase.CreateAsync(kind, postgres, Ct);
        var contexts = database.CreateContexts();
        var arr = ArrRows.Service(ArrKind.Radarr, "Radarr", "http://radarr.test", T0);
        var library = new Library { Name = "Movies", Type = LibraryTypeNames.Movies, CreatedAt = T0 };
        var items = Enumerable.Range(0, 4).Select(i => NewItem(library.Id, $"Movie {i}")).ToList();
        var (first, second, third) = (Guid.CreateVersion7(), Guid.CreateVersion7(), Guid.CreateVersion7());
        var service = arr.Id.ToString("D");
        var ordered = OldFiles(new OldFile(third, "/m/c.mkv", 3000, 3, arr.Id, 30), new OldFile(first, "/m/a.mkv", 1000, 1, arr.Id, 30),
            new OldFile(second, "/m/b.mkv", 2000, 2, arr.Id, 30));
        var withoutInstance = OldFiles(new OldFile(first, "/m/x.mkv", 1000, 9));
        // Postgres text of a row ArrRequestTargets rewrote through jsonb.
        var spaced = $$"""[{"path": "/m/a.mkv", "size": 1000, "arrFileId": 4, "arrEntryId": 40, "instanceId": "{{service}}", "mediaFileId": "{{first}}"}, {"path": "/m/b.mkv", "size": 5, "arrFileId": null, "instanceId": "{{service}}", "mediaFileId": "{{second}}"}]""";
        var trash = CleanupFiles.Write([new CleanupDeletedFile(first, "/m/t.mkv", 7)]);
        var candidates = new[]
        {
            NewCandidate(items[0], CleanupAction.DeleteViaManager, ordered), NewCandidate(items[1], CleanupAction.DeleteViaManager, withoutInstance),
            NewCandidate(items[2], CleanupAction.DeleteViaManager, spaced), NewCandidate(items[3], CleanupAction.MoveToTrash, trash),
        };

        await using (var db = contexts.CreateDbContext())
        {
            await db.GetService<IMigrator>().MigrateAsync(NeutralCoreTablesHarness.MigrationBefore(db, Migration), cancellationToken: Ct);
            await OldSchemaRows.InsertAsync(db, kind, [arr], Ct);
            db.Libraries.Add(library);
            db.Items.AddRange(items);
            db.CleanupCandidates.AddRange(candidates);
            await db.SaveChangesAsync(Ct);
            await db.GetService<IMigrator>().MigrateAsync(LastMigrationOf(db), cancellationToken: Ct);
        }

        var up = await FilesAsync(contexts);
        AssertStored(kind,
            $$"""[{"mediaFileId":"{{third}}","path":"/m/c.mkv","size":3000,"fileKey":"3","serviceId":"{{service}}","entryKey":"30"},{"mediaFileId":"{{first}}","path":"/m/a.mkv","size":1000,"fileKey":"1","serviceId":"{{service}}","entryKey":"30"},{"mediaFileId":"{{second}}","path":"/m/b.mkv","size":2000,"fileKey":"2","serviceId":"{{service}}","entryKey":"30"}]""",
            up[candidates[0].Id]);
        Assert.Equal(
            [new CleanupDeletedFile(third, "/m/c.mkv", 3000, "3", arr.Id, "30"), new CleanupDeletedFile(first, "/m/a.mkv", 1000, "1", arr.Id, "30"),
                new CleanupDeletedFile(second, "/m/b.mkv", 2000, "2", arr.Id, "30")],
            CleanupFiles.Read(up[candidates[0].Id]));
        AssertStored(kind, $$"""[{"mediaFileId":"{{first}}","path":"/m/x.mkv","size":1000,"fileKey":"9"}]""", up[candidates[1].Id]);
        AssertStored(kind,
            $$"""[{"path": "/m/a.mkv", "size": 1000, "fileKey": "4", "entryKey": "40", "serviceId": "{{service}}", "mediaFileId": "{{first}}"}, {"path": "/m/b.mkv", "size": 5, "fileKey": null, "serviceId": "{{service}}", "mediaFileId": "{{second}}"}]""",
            up[candidates[2].Id]);
        Assert.Equal(trash, up[candidates[3].Id]);
        await using (var db = contexts.CreateDbContext())
            Assert.Equal("request-backend,media-manager", await db.ExternalServices.Where(s => s.Id == arr.Id).Select(s => s.Points).SingleAsync(Ct));

        await using (var db = contexts.CreateDbContext())
            await db.GetService<IMigrator>().MigrateAsync(NeutralCoreTablesHarness.MigrationBefore(db, Migration), cancellationToken: Ct);

        var down = await FilesAsync(contexts);
        AssertStored(kind, ordered, down[candidates[0].Id]);
        AssertStored(kind, withoutInstance, down[candidates[1].Id]);
        AssertStored(kind, spaced, down[candidates[2].Id]);
        Assert.Equal(trash, down[candidates[3].Id]);
        await using (var db = contexts.CreateDbContext())
            Assert.DoesNotContain("Points", await OldSchemaRows.ColumnsAsync(db, kind, "ExternalService", Ct));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task A_failure_code_of_200_characters_is_stored(DatabaseKind kind)
    {
        using var database = await TestDatabase.CreateAsync(kind, postgres, Ct);
        var contexts = database.CreateContexts();
        var code = "org.example.shop." + new string('x', MediaRequest.MaxFailureCodeLength - 17);
        var request = NewRequest(out var user);
        request.FailureCode = code;
        await using (var db = contexts.CreateDbContext())
        {
            db.Users.Add(user);
            db.MediaRequests.Add(request);
            await db.SaveChangesAsync(Ct);
        }

        await using var check = contexts.CreateDbContext();
        Assert.Equal((200, code), (code.Length, await check.MediaRequests.Where(r => r.Id == request.Id).Select(r => r.FailureCode).SingleAsync(Ct)));
    }

    private static MediaRequest NewRequest(out User user)
    {
        user = new User { Name = "Anna", NameKey = "ANNA", CreatedAt = T0 };
        return new MediaRequest
        {
            UserId = user.Id, Kind = DiscoverKind.Movie, Title = "Dune", CatalogueProvider = TransitionalCatalogue.TmdbProviderId, CatalogueKey = "438631",
            CreatedAt = T0,
        };
    }

    public static TheoryData<DatabaseKind, string> GuardBranches
    {
        get
        {
            var data = new TheoryData<DatabaseKind, string>();
            foreach (var kind in new AllDatabaseKinds())
            {
                foreach (var branch in Branches)
                    data.Add(kind, branch);
            }
            return data;
        }
    }

    private static readonly string[] Branches =
    [
        "entry-key-abc", "file-key-x", "file-key-leading-zero", "file-key-above-int", "service-of-another-addon", "failure-code-65", "restored-too-long",
    ];

    [Theory]
    [MemberData(nameof(GuardBranches))]
    public async Task Down_refuses_a_row_the_old_columns_cannot_hold_and_changes_nothing(DatabaseKind kind, string branch)
    {
        using var database = await TestDatabase.CreateAsync(kind, postgres, Ct);
        var contexts = database.CreateContexts();
        var arr = ArrRows.Service(ArrKind.Radarr, "Radarr", "http://radarr.test", T0);
        var other = new ExternalService
        {
            AddonId = "org.example.shop", Kind = "shop", Name = "Shop", BaseUrl = "http://shop.test", SecretEncrypted = "x", CreatedAt = T0,
            Points = "media-manager",
        };
        var library = new Library { Name = "Movies", Type = LibraryTypeNames.Movies, CreatedAt = T0 };
        var item = NewItem(library.Id, "Dune");
        var file = new CleanupDeletedFile(Guid.CreateVersion7(), "/m/dune.mkv", 1000, "5", arr.Id, "50");
        file = branch switch
        {
            "entry-key-abc" => file with { EntryKey = "abc" },
            "file-key-x" => file with { FileKey = "x" },
            "file-key-leading-zero" => file with { FileKey = "007" },
            "file-key-above-int" => file with { FileKey = "2147483648" },
            "service-of-another-addon" => file with { ServiceId = other.Id },
            "restored-too-long" => file with { Path = file.Path + new string('p', CleanupCandidate.MaxFilesDeletedLength - CleanupFiles.Write([file]).Length) },
            _ => file,
        };
        var candidate = NewCandidate(item, CleanupAction.DeleteViaManager, CleanupFiles.Write([file]));
        if (branch == "restored-too-long")
            Assert.Equal(CleanupCandidate.MaxFilesDeletedLength, candidate.FilesDeleted.Length);
        var request = NewRequest(out var user);
        request.FailureCode = branch == "failure-code-65" ? new string('c', 65) : "media_request.arr_failed";
        await using (var db = contexts.CreateDbContext())
        {
            db.AddRange(arr, other, library, item, candidate, user, request);
            await db.SaveChangesAsync(Ct);
        }

        await using (var db = contexts.CreateDbContext())
        {
            var error = await Assert.ThrowsAnyAsync<DbException>(async () =>
                await db.GetService<IMigrator>().MigrateAsync(NeutralCoreTablesHarness.MigrationBefore(db, Migration), cancellationToken: Ct));
            Assert.Contains(kind == DatabaseKind.Sqlite ? "ManagerEntryKeysDownGuard" : "ManagerEntryKeys cannot be reverted", error.Message, StringComparison.Ordinal);
        }

        await using var check = contexts.CreateDbContext();
        Assert.EndsWith(Migration, (await check.Database.GetAppliedMigrationsAsync(Ct)).Last(), StringComparison.Ordinal);
        Assert.Equal(candidate.FilesDeleted, await check.CleanupCandidates.Where(c => c.Id == candidate.Id).Select(c => c.FilesDeleted).SingleAsync(Ct));
        Assert.Equal(request.FailureCode, await check.MediaRequests.Where(r => r.Id == request.Id).Select(r => r.FailureCode).SingleAsync(Ct));
        Assert.Equal(["media-manager", "request-backend,media-manager"],
            await check.ExternalServices.OrderBy(s => s.Points).Select(s => s.Points).ToListAsync(Ct));
    }

    /// <summary>A <c>FilesDeleted</c> element as the code before <c>ManagerEntryKeys</c> wrote it.</summary>
    private sealed record OldFile(Guid MediaFileId, string Path, long Size, int? ArrFileId = null, Guid? InstanceId = null, int? ArrEntryId = null);
}
