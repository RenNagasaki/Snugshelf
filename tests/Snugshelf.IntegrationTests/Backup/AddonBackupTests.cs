using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Snugshelf.Core.Data;
using Snugshelf.Core.Entities;
using Snugshelf.IntegrationTests.Addons;
using Snugshelf.IntegrationTests.Database;
using Snugshelf.IntegrationTests.Postgres;
using Snugshelf.Server.Backup;
using static Snugshelf.IntegrationTests.Backup.BackupTestSupport;

namespace Snugshelf.IntegrationTests.Backup;

/// <summary><c>/config/addons</c> in the backup archive (M8 addon installation, WP 14): manifest flag, swap on restore, <c>packages/</c> kept. Both providers.</summary>
public sealed class AddonBackupTests(PostgresFixture postgres) : IDisposable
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

    private async Task<TestDatabase> StartedDatabaseAsync(DatabaseKind kind)
    {
        var db = await TestDatabase.CreateAsync(kind, postgres, Ct);
        _databases.Add(db);
        await (await StartOkAsync(db, AdminSetup)).DisposeAsync();
        return db;
    }

    private static string AddonsDirectory(TestDatabase db) => AddonFixtures.AddonsRoot(db);

    private static async Task WriteAsync(TestDatabase db, string relative, byte[] content)
    {
        var path = Path.Combine(AddonsDirectory(db), relative);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        await File.WriteAllBytesAsync(path, content, Ct);
    }

    private static List<string> Files(string root) => !Directory.Exists(root)
        ? []
        : Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories)
            .Select(f => Path.GetRelativePath(root, f).Replace(Path.DirectorySeparatorChar, '/'))
            .Order(StringComparer.Ordinal)
            .ToList();

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Backup_holds_the_version_folders_and_restore_swaps_them_keeping_the_current_packages(DatabaseKind kind)
    {
        var db = await StartedDatabaseAsync(kind);
        await WriteAsync(db, "org.example.a/1.0.0/addon.json", [1]);
        await WriteAsync(db, "org.example.a/1.0.0/lib/A.dll", [2, 3]);
        await WriteAsync(db, "packages/org.example.p-1.0.0.zip", [4]);
        await WriteAsync(db, ".staging/org.example.s/addon.json", [5]);

        var archive = await BackupAsync(db);

        Assert.True((await BackupArchive.ReadManifestAsync(archive, Ct)).Addons);
        var extracted = Path.Combine(db.Root, "extracted");
        await BackupArchive.ExtractAsync(archive, extracted, null, Ct);
        Assert.Equal(["org.example.a/1.0.0/addon.json", "org.example.a/1.0.0/lib/A.dll"], Files(Path.Combine(extracted, BackupArchive.AddonsFolder)));

        File.Delete(Path.Combine(AddonsDirectory(db), "org.example.a", "1.0.0", "lib", "A.dll"));
        await WriteAsync(db, "org.example.b/2.0.0/addon.json", [6]);
        await WriteAsync(db, "packages/org.example.q-2.0.0.zip", [7]);
        await RestoreOkAsync(db, archive);

        Assert.Equal(
            ["org.example.a/1.0.0/addon.json", "org.example.a/1.0.0/lib/A.dll", "packages/org.example.p-1.0.0.zip", "packages/org.example.q-2.0.0.zip"],
            Files(AddonsDirectory(db)));
        Assert.Equal([2, 3], await File.ReadAllBytesAsync(Path.Combine(AddonsDirectory(db), "org.example.a", "1.0.0", "lib", "A.dll"), Ct));
        Assert.Equal([7], await File.ReadAllBytesAsync(Path.Combine(AddonsDirectory(db), "packages", "org.example.q-2.0.0.zip"), Ct));
        Assert.False(Directory.Exists(AddonsDirectory(db) + ".restore-old"));
        Assert.False(Directory.Exists(AddonsDirectory(db) + ".restore-new"));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task An_archive_with_the_flag_and_no_addons_restores_an_empty_folder(DatabaseKind kind)
    {
        var db = await StartedDatabaseAsync(kind);
        var archive = await BackupAsync(db);
        Assert.True((await BackupArchive.ReadManifestAsync(archive, Ct)).Addons);

        await WriteAsync(db, "org.example.b/2.0.0/addon.json", [6]);
        await WriteAsync(db, "packages/org.example.q-2.0.0.zip", [7]);
        await RestoreOkAsync(db, archive);

        Assert.Equal(["packages/org.example.q-2.0.0.zip"], Files(AddonsDirectory(db)));
        Assert.Equal(["packages"], Directory.EnumerateDirectories(AddonsDirectory(db)).Select(Path.GetFileName));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task An_archive_without_the_flag_keeps_the_current_folder(DatabaseKind kind)
    {
        var db = await StartedDatabaseAsync(kind);
        var archive = await BackupAsync(db);
        await RewriteManifestAsync(archive, m => Assert.True(m.Remove("addons")));
        Assert.False((await BackupArchive.ReadManifestAsync(archive, Ct)).Addons);

        await WriteAsync(db, "org.example.b/2.0.0/addon.json", [6]);
        await RestoreOkAsync(db, archive);

        Assert.Equal(["org.example.b/2.0.0/addon.json"], Files(AddonsDirectory(db)));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task A_restored_row_without_its_folder_loads_as_missing(DatabaseKind kind)
    {
        var db = await StartedDatabaseAsync(kind);
        await AddonFixtures.AddStateAsync(db, "org.example.gone", "1.0.0");
        var archive = await BackupAsync(db);

        await WriteAsync(db, "org.example.gone/1.0.0/addon.json", [1]);
        await RestoreOkAsync(db, archive);
        Assert.Empty(Files(AddonsDirectory(db)));
        await (await StartOkAsync(db)).DisposeAsync();

        var state = await AddonFixtures.StateAsync(db, "org.example.gone");
        Assert.Equal(AddonStatus.Missing, state.Status);
        Assert.Equal("The folder of version 1.0.0 is not installed.", state.Reason);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task The_backup_before_the_addon_installation_migration_has_no_addons(DatabaseKind kind)
    {
        var db = await TestDatabase.CreateEmptyAsync(kind, postgres, Ct);
        _databases.Add(db);
        await (await StartOkAsync(db, AdminSetup)).DisposeAsync();
        string previous;
        await using (var context = db.CreateContexts().CreateDbContext())
        {
            var all = context.Database.GetMigrations().ToList();
            var index = all.FindIndex(id => id.EndsWith(BackupService.AddonInstallationMigration, StringComparison.Ordinal));
            Assert.True(index > 0);
            previous = all[index - 1];
            await context.GetService<IMigrator>().MigrateAsync(previous, cancellationToken: Ct);
        }
        await WriteAsync(db, "org.example.a/1.0.0/addon.json", [1]);

        await (await StartOkAsync(db)).DisposeAsync();

        var archive = Assert.Single(BackupService.List(BackupDirectory(db), BackupArchiveKind.Backup));
        var manifest = await BackupArchive.ReadManifestAsync(archive, Ct);
        Assert.Equal(previous, manifest.LastMigration);
        Assert.False(manifest.Addons);
        var extracted = Path.Combine(db.Root, "extracted");
        await BackupArchive.ExtractAsync(archive, extracted, null, Ct);
        Assert.False(Directory.Exists(Path.Combine(extracted, BackupArchive.AddonsFolder)));
        Assert.Equal(["org.example.a/1.0.0/addon.json"], Files(AddonsDirectory(db)));
    }
}
