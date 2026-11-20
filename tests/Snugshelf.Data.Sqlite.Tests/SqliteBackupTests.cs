using Microsoft.Data.Sqlite;
using Snugshelf.Data.Backup;
using Snugshelf.Data.Sqlite;
using Snugshelf.Data.Sqlite.Backup;

namespace Snugshelf.Data.Sqlite.Tests;

/// <summary>SQLite-Backup ohne EF: <c>VACUUM INTO</c> ohne Marke, Restore in eine neue Datei, Verwerfen lässt die alte unberührt.</summary>
public sealed class SqliteBackupTests : IDisposable
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private readonly string _dir = Directory.CreateTempSubdirectory("snugshelf-sqlite-backup-").FullName;

    public void Dispose()
    {
        SqliteConnection.ClearAllPools();
        Directory.Delete(_dir, recursive: true);
    }

    private SqliteProvider NewDatabase(string name, string value)
    {
        var provider = new SqliteProvider(Path.Combine(_dir, name + ".db"));
        Execute(provider.DatabasePath, $"CREATE TABLE t (v TEXT); INSERT INTO t VALUES ('{value}');");
        return provider;
    }

    private static void Execute(string path, string sql)
    {
        using var connection = new SqliteConnection($"Data Source={path};Pooling=false");
        connection.Open();
        using var command = connection.CreateCommand();
        command.CommandText = sql;
        command.ExecuteNonQuery();
    }

    private static string? Value(string path)
    {
        using var connection = new SqliteConnection($"Data Source={path};Pooling=false");
        connection.Open();
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT v FROM t";
        return command.ExecuteScalar() as string;
    }

    private static RestoreMarker Marker() =>
        new(RestoreMarkerState.InProgress, new DateTimeOffset(2026, 11, 1, 3, 0, 0, TimeSpan.Zero), true, "pre-restore-1.snugshelf-backup", DateTimeOffset.UtcNow);

    [Fact]
    public async Task Dump_leaves_the_restore_marker_out_and_restore_replaces_the_database()
    {
        var source = NewDatabase("source", "archived");
        // Eine Marke in der Quelle (z. B. nach einem Restore ohne Start) kommt nicht ins Archiv.
        Execute(source.DatabasePath, $"CREATE TABLE {RestoreMarkerTable.Name} (\"State\" TEXT)");
        var dump = Path.Combine(_dir, "dump.sqlite");
        await source.CreateBackup().DumpAsync(dump, Ct);
        Assert.Null(await new SqliteProvider(dump).CreateBackup().ReadMarkerAsync(Ct));

        var target = NewDatabase("target", "current");
        var restore = target.CreateBackup();
        await using (var staged = await restore.StageRestoreAsync(dump, Marker(), Ct))
        {
            Assert.Empty(await staged.ReadAppliedMigrationsAsync(Ct));
            Assert.Equal("current", Value(target.DatabasePath));
            await staged.CommitAsync(Ct);
        }

        Assert.Equal("archived", Value(target.DatabasePath));
        Assert.False(File.Exists(target.DatabasePath + SqliteBackup.StagingSuffix));
        Assert.Equal(Marker() with { CreatedAt = default }, (await restore.ReadMarkerAsync(Ct))! with { CreatedAt = default });
        await restore.SetMarkerReadyAsync(Ct);
        Assert.Equal(RestoreMarkerState.Ready, (await restore.ReadMarkerAsync(Ct))!.State);
    }

    [Fact]
    public async Task Discarded_restore_leaves_the_old_database_untouched()
    {
        var source = NewDatabase("source", "archived");
        var dump = Path.Combine(_dir, "dump.sqlite");
        await source.CreateBackup().DumpAsync(dump, Ct);
        var target = NewDatabase("target", "current");

        await using (await target.CreateBackup().StageRestoreAsync(dump, Marker(), Ct))
        {
            // Kein Commit, z. B. weil der Abgleich mit dem Manifest scheitert.
        }

        Assert.Equal("current", Value(target.DatabasePath));
        Assert.Null(await target.CreateBackup().ReadMarkerAsync(Ct));
        Assert.False(File.Exists(target.DatabasePath + SqliteBackup.StagingSuffix));
    }

    [Fact]
    public async Task Damaged_dump_is_rejected_before_anything_changes()
    {
        var target = NewDatabase("target", "current");
        var dump = Path.Combine(_dir, "broken.sqlite");
        await File.WriteAllTextAsync(dump, "not a database", Ct);

        await Assert.ThrowsAsync<DatabaseBackupException>(() => target.CreateBackup().StageRestoreAsync(dump, Marker(), Ct));
        Assert.Equal("current", Value(target.DatabasePath));
    }
}
