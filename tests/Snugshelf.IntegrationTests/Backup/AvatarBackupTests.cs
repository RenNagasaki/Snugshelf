using Snugshelf.Core.Data;
using Snugshelf.IntegrationTests.Database;
using Snugshelf.IntegrationTests.Postgres;
using Snugshelf.Server.Avatars;
using Snugshelf.Server.Backup;
using static Snugshelf.IntegrationTests.Backup.BackupTestSupport;

namespace Snugshelf.IntegrationTests.Backup;

/// <summary><c>/config/avatars</c> in the backup archive (D155 (r)): written with the dump, brought back by <c>db restore</c>. Both providers.</summary>
public sealed class AvatarBackupTests(PostgresFixture postgres) : IDisposable
{
    private readonly List<TestDatabase> _databases = [];

    public void Dispose()
    {
        foreach (var db in _databases)
        {
            if (db.ConnectionString is { } connectionString)
                PostgresFixture.ClearPools(connectionString);
            db.Dispose();
        }
    }

    private static string AvatarsDirectory(TestDatabase db) => Path.Combine(ConfigDirectory(db), AvatarStore.FolderName);

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Backup_holds_the_avatar_files_and_restore_brings_a_deleted_one_back(DatabaseKind kind)
    {
        var db = await TestDatabase.CreateAsync(kind, postgres, Ct);
        _databases.Add(db);
        await (await StartOkAsync(db, AdminSetup)).DisposeAsync();
        var folder = Directory.CreateDirectory(AvatarsDirectory(db)).FullName;
        var logo = Path.Combine(folder, "logo-0a1b2c3d.webp");
        await File.WriteAllBytesAsync(logo, [1, 2, 3, 4], Ct);
        await File.WriteAllBytesAsync(Path.Combine(folder, ".upload-unfinished"), [9], Ct);

        var archive = await BackupAsync(db);

        var extracted = Path.Combine(db.Root, "extracted");
        await BackupArchive.ExtractAsync(archive, extracted, null, Ct);
        Assert.Equal(["logo-0a1b2c3d.webp"], Directory.EnumerateFiles(Path.Combine(extracted, BackupArchive.AvatarsFolder)).Select(Path.GetFileName));

        File.Delete(logo);
        await RestoreOkAsync(db, archive);

        Assert.Equal([1, 2, 3, 4], await File.ReadAllBytesAsync(logo, Ct));
    }
}
