using Microsoft.EntityFrameworkCore;
using Snugshelf.Core.Data;
using Snugshelf.Core.Entities;
using Snugshelf.IntegrationTests.Postgres;
using Snugshelf.Server.Database;
using Snugshelf.Server.Startup;

namespace Snugshelf.IntegrationTests.Database;

/// <summary>
/// Template databases (plan 2026-12-02-pg18-diagnosis, T5): a copy is in the state <c>db upgrade</c> leaves on a fresh
/// database, the host takes the normal path on it, copies are independent. In the timing collection because one test
/// redirects the process-wide timing records.
/// </summary>
[Collection(typeof(TestRunTimingsCollection))]
public sealed class DatabaseTemplateTests(PostgresFixture postgres)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Copy_has_every_migration_and_nothing_a_first_start_writes(DatabaseKind kind)
    {
        using var db = await TestDatabase.CreateAsync(kind, postgres, Ct);

        // Files first: opening the SQLite copy creates its -shm and -wal files.
        var config = Path.Combine(db.Root, "config");
        var files = Directory.EnumerateFiles(config, "*", SearchOption.AllDirectories)
            .Select(f => Path.GetRelativePath(config, f).Replace('\\', '/')).Order(StringComparer.Ordinal).ToList();
        Assert.Equal(kind == DatabaseKind.Sqlite ? ["data/snugshelf.db", ProviderLockFile.FileName] : [ProviderLockFile.FileName], files);
        Assert.Equal(kind.Name(), new ProviderLockFile(config).Read());

        await using var context = db.CreateContexts().CreateDbContext();
        Assert.Equal(context.Database.GetMigrations(), await context.Database.GetAppliedMigrationsAsync(Ct));
        Assert.Equal(kind.Name(), (await context.DatabaseInfo.SingleAsync(Ct)).Provider);
        Assert.Equal(0, await context.Jobs.CountAsync(Ct));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Host_on_a_copy_starts_without_migrating_or_repairing_the_lock_file(DatabaseKind kind)
    {
        using var db = await TestDatabase.CreateAsync(kind, postgres, Ct);

        await using var host = await db.StartHostAsync(Ct);

        Assert.True(host.ExitCode == ExitCodes.Ok, host.Messages);
        Assert.DoesNotContain("was missing", host.Messages, StringComparison.Ordinal);
        Assert.DoesNotContain("Applying", host.Messages, StringComparison.Ordinal);
        Assert.DoesNotContain("Backup before the migration", host.Messages, StringComparison.Ordinal);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Two_copies_are_independent(DatabaseKind kind)
    {
        using var first = await TestDatabase.CreateAsync(kind, postgres, Ct);
        using var second = await TestDatabase.CreateAsync(kind, postgres, Ct);
        var library = new Library { Name = "Only in the first", Type = "movies", CreatedAt = DateTimeOffset.UtcNow };

        await using (var context = first.CreateContexts().CreateDbContext())
        {
            context.Libraries.Add(library);
            await context.SaveChangesAsync(Ct);
        }

        await using (var context = first.CreateContexts().CreateDbContext())
            Assert.Equal(["Only in the first"], await context.Libraries.Select(l => l.Name).ToListAsync(Ct));
        await using (var context = second.CreateContexts().CreateDbContext())
            Assert.Equal(0, await context.Libraries.CountAsync(Ct));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Template_creation_is_recorded_once_and_its_folder_removed_on_dispose(DatabaseKind kind)
    {
        var directory = TestRunTimingsTests.NewTempDirectory();
        var previous = TestRunTimings.Redirect(directory);
        try
        {
            string root;
            await using (var templates = new DatabaseTemplates(postgres))
            {
                root = templates.Root;
                var template = await templates.GetAsync(kind, Ct);
                Assert.Same(template, await templates.GetAsync(kind, Ct));
                Assert.True(Directory.Exists(root));
            }
            Assert.False(Directory.Exists(root));

            var record = Assert.Single(TestRunTimingsTests.OwnRecords(File.ReadAllLines(TestRunTimings.FilePath(directory))));
            Assert.Equal(("template-create", kind.Name()), (record["event"], record["kind"]));
            Assert.True(long.TryParse(record["ms"], System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out _), record["ms"]);
            Assert.Equal("", record["startup_ms"]);
        }
        finally
        {
            TestRunTimings.Redirect(previous);
            Directory.Delete(directory, recursive: true);
        }
    }
}
