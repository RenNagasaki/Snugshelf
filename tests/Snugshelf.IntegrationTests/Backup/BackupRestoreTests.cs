using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using Snugshelf.Core.Data;
using Snugshelf.Core.Entities;
using Snugshelf.Core.Jobs;
using Snugshelf.Core.Security;
using Snugshelf.Data;
using Snugshelf.Data.Backup;
using Snugshelf.Data.Lifecycle;
using Snugshelf.IntegrationTests.Database;
using Snugshelf.IntegrationTests.Postgres;
using Snugshelf.LibraryTypes.Video;
using Snugshelf.Server.Backup;
using Snugshelf.Server.Database;
using Snugshelf.Server.Jobs;
using Snugshelf.Server.Startup;
using static Snugshelf.IntegrationTests.Backup.BackupTestSupport;

namespace Snugshelf.IntegrationTests.Backup;

/// <summary>
/// Backup und Restore auf beiden Providern (DATABASE.md „Backup und Restore“, D50, D52, D55, Roadmap M1): der CI-Restore-Test.
/// </summary>
public sealed class BackupRestoreTests(PostgresFixture postgres) : IDisposable
{
    private readonly List<TestDatabase> _databases = [];

    private async Task<TestDatabase> NewDatabaseAsync(DatabaseKind kind, bool empty = false)
    {
        var db = empty ? await TestDatabase.CreateEmptyAsync(kind, postgres, Ct) : await TestDatabase.CreateAsync(kind, postgres, Ct);
        _databases.Add(db);
        return db;
    }

    /// <summary>Npgsql-Pools dieser DBs leeren: Sonst halten viele Hosts und Kontexte im vollen Lauf zu viele Verbindungen offen.</summary>
    public void Dispose()
    {
        foreach (var db in _databases)
        {
            if (db.ConnectionString is { } connectionString)
                PostgresFixture.ClearPools(connectionString);
            db.Dispose();
        }
    }

    private const string Secret = "arr api key 0123456789";
    private const string ProtectorPurpose = "Snugshelf.Tests.Backup";

    private static Task<SnugshelfDbContext> ContextAsync(TestDatabase db) => Task.FromResult(db.CreateContexts().CreateDbContext());

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Backup_restores_into_an_empty_database_with_rows_and_a_decryptable_secret(DatabaseKind kind)
    {
        var source = await NewDatabaseAsync(kind);
        await using (var host = await StartOkAsync(source, AdminSetup))
        {
            // Ein Secret wie ein *arr-Key: per Data Protection mit dem Ring aus /config/keys verschlüsselt in der DB.
            var protectedSecret = host.Services.GetRequiredService<IDataProtectionProvider>().CreateProtector(ProtectorPurpose).Protect(Secret);
            await using var context = await ContextAsync(source);
            context.AdminNotices.Add(new AdminNotice { Code = "test.secret", Message = protectedSecret, CreatedAt = DateTimeOffset.UtcNow, LastSeenAt = DateTimeOffset.UtcNow });
            await context.SaveChangesAsync(Ct);
        }
        var generation = await GenerationAsync(source, "root");
        var archive = await BackupAsync(source);
        var manifest = await BackupArchive.ReadManifestAsync(archive, Ct);
        Assert.Equal(kind.Name(), manifest.Provider);
        Assert.False(manifest.Encrypted);
        Assert.Null(manifest.DataAsOf);
        Assert.Equal(manifest.Migrations[^1], manifest.LastMigration);

        // Leere Ziel-DB auf einer anderen Installation: kein pre-restore-Archiv, Schlüssel kommen aus dem Archiv.
        // Empty: a restore into a database without schema of a fresh install.
        var target = await NewDatabaseAsync(kind, empty: true);
        var output = await RestoreOkAsync(target, archive, "--keep-logins");
        Assert.Contains("no pre-restore archive", output, StringComparison.Ordinal);
        Assert.Empty(BackupService.List(BackupDirectory(target), BackupArchiveKind.PreRestore));
        var marker = await ReadMarkerAsync(target);
        Assert.NotNull(marker);
        Assert.Equal(RestoreMarkerState.Ready, marker.State);
        Assert.True(marker.KeepLogins);
        Assert.Null(marker.PreRestoreArchive);
        Assert.Equal(manifest.CreatedAt, marker.ArchivedAt, TimeSpan.FromMilliseconds(1));
        Assert.Equal(kind.Name(), new ProviderLockFile(ConfigDirectory(target)).Read());

        await using (var host = await StartOkAsync(target))
        {
            await using var context = await ContextAsync(target);
            var notice = await context.AdminNotices.SingleAsync(n => n.Code == "test.secret", Ct);
            Assert.Equal(Secret, host.Services.GetRequiredService<IDataProtectionProvider>().CreateProtector(ProtectorPurpose).Unprotect(notice.Message));
            var audit = await context.SecurityAudits.SingleAsync(a => a.Kind == SecurityAuditKind.DatabaseRestored, Ct);
            Assert.Contains("\"keepLogins\":true", audit.Detail, StringComparison.Ordinal);
            Assert.True(await context.AdminNotices.AnyAsync(n => n.Code == BackupErrors.Restored, Ct));
        }
        Assert.Equal(generation, await GenerationAsync(target, "root"));
        Assert.Null(await ReadMarkerAsync(target));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Restore_over_a_used_database_saves_it_first_and_the_next_start_runs_the_follow_up(DatabaseKind kind)
    {
        var db = await NewDatabaseAsync(kind);
        await (await StartOkAsync(db, AdminSetup)).DisposeAsync();
        var generation = await GenerationAsync(db, "root");
        await using (var context = await ContextAsync(db))
        {
            context.Jobs.Add(new Job { Kind = JobKinds.RebuildPlayCounts, State = JobState.Queued, CreatedAt = DateTimeOffset.UtcNow });
            context.Jobs.Add(new Job { Kind = JobKinds.DbMaintenance, State = JobState.Running, CreatedAt = DateTimeOffset.UtcNow, StartedAt = DateTimeOffset.UtcNow });
            context.Libraries.Add(new Library { Name = "Old films", Type = VideoTypeNames.Movies, DeletingAt = DateTimeOffset.UtcNow });
            await context.SaveChangesAsync(Ct);
        }
        var archive = await BackupAsync(db);

        // Nach dem Archiv geändert: ein neuer User, der nach dem Restore fehlt.
        await using (var context = await ContextAsync(db))
        {
            context.Users.Add(new User { Name = "later", NameKey = "later", CreatedAt = DateTimeOffset.UtcNow });
            await context.SaveChangesAsync(Ct);
        }

        var output = await RestoreOkAsync(db, archive);
        var preRestore = Assert.Single(BackupService.List(BackupDirectory(db), BackupArchiveKind.PreRestore));
        Assert.Contains(Path.GetFileName(preRestore), output, StringComparison.Ordinal);
        Assert.Equal("pre-restore", (await BackupArchive.ReadManifestAsync(preRestore, Ct)).Kind);
        var marker = await ReadMarkerAsync(db);
        Assert.Equal(new { State = RestoreMarkerState.Ready, KeepLogins = false, Archive = (string?)Path.GetFileName(preRestore) },
            new { marker!.State, marker.KeepLogins, Archive = marker.PreRestoreArchive });

        // Erweiterungspunkte (D63): ein Nachlauf-Schritt im Kontext und in der Transaktion des Nachlaufs, ein Startschritt.
        var step = new RecordingFollowUpStep();
        var startup = new RecordingStartupStep();
        await using (var host = await StartOkWithAsync(db, s =>
        {
            s.AddSingleton<IRestoreFollowUpStep>(step);
            s.AddSingleton<IStartupStep>(startup);
        }))
        {
            Assert.Equal(1, step.Runs);
            Assert.False(step.KeepLogins);
            Assert.True(step.SawTransaction);
            Assert.True(step.Committed);
            Assert.Equal(1, startup.Runs);
            await using var context = await ContextAsync(db);
            var steps = System.Text.Json.Nodes.JsonNode.Parse((await context.SecurityAudits.SingleAsync(a => a.Kind == SecurityAuditKind.DatabaseRestored, Ct)).Detail)!["steps"]!;
            Assert.Equal(7, (int)steps["recorded"]!);
            // Der Schritt der Wiedergabe (M3 0b) schließt offene Sessions immer, hier gab es keine.
            Assert.Equal(0, (int)steps["closedSessions"]!);
            Assert.False(await context.Users.AnyAsync(u => u.Name == "later", Ct));
            // Nur die beiden aus dem Archiv (eine spätere Wiederaufnahme von library-delete, D53, zählt nicht mit).
            var jobs = await context.Jobs.AsNoTracking()
                .Where(j => j.Kind == JobKinds.RebuildPlayCounts || j.Kind == JobKinds.DbMaintenance).ToListAsync(Ct);
            Assert.Equal(2, jobs.Count);
            Assert.All(jobs, j => Assert.Equal((JobState.Interrupted, JobErrors.DbRestored), (j.State, j.Error)));
            var audit = await context.SecurityAudits.SingleAsync(a => a.Kind == SecurityAuditKind.DatabaseRestored, Ct);
            Assert.Contains(Path.GetFileName(preRestore), audit.Detail, StringComparison.Ordinal);
            var notice = await context.AdminNotices.SingleAsync(n => n.Code == BackupErrors.Restored, Ct);
            Assert.Contains(Path.GetFileName(preRestore), notice.Message, StringComparison.Ordinal);
            Assert.Contains("Old films", notice.Message, StringComparison.Ordinal);
            Assert.Contains("mass-loss", notice.Message, StringComparison.Ordinal);
        }
        Assert.Equal(generation + 1, await GenerationAsync(db, "root"));
        Assert.Null(await ReadMarkerAsync(db));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Repeated_restores_keep_the_first_pre_restore_archive_and_rotation_keeps_three(DatabaseKind kind)
    {
        var db = await NewDatabaseAsync(kind);
        await (await StartOkAsync(db)).DisposeAsync();
        var archive = await BackupAsync(db);

        // Zwei Restores ohne Start dazwischen: der zweite legt kein neues pre-restore-Archiv an und übernimmt das erste.
        await RestoreOkAsync(db, archive);
        var first = Assert.Single(BackupService.List(BackupDirectory(db), BackupArchiveKind.PreRestore));
        await RestoreOkAsync(db, archive);
        Assert.Single(BackupService.List(BackupDirectory(db), BackupArchiveKind.PreRestore));
        Assert.Equal(Path.GetFileName(first), (await ReadMarkerAsync(db))!.PreRestoreArchive);

        // S-3: mit Start zwischen den Restores entsteht je Restore eins, das vierte verdrängt das älteste.
        for (var i = 0; i < 3; i++)
        {
            await (await StartOkAsync(db)).DisposeAsync();
            await RestoreOkAsync(db, archive);
        }
        var kept = BackupService.List(BackupDirectory(db), BackupArchiveKind.PreRestore);
        Assert.Equal(BackupService.PreRestoreKeepCount, kept.Count);
        Assert.DoesNotContain(first, kept);
        Assert.Single(BackupService.List(BackupDirectory(db), BackupArchiveKind.Backup));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Archives_with_a_changed_manifest_are_rejected(DatabaseKind kind)
    {
        var db = await NewDatabaseAsync(kind);
        await (await StartOkAsync(db)).DisposeAsync();
        var archive = await BackupAsync(db);

        var newer = archive + ".newer" + BackupArchive.FileExtension;
        File.Copy(archive, newer);
        await RewriteManifestAsync(newer, m => m["migrations"]!.AsArray().Add("99991231235959_FromTheFuture"));
        var (code, _, error) = await DbAsync(db, "restore", newer);
        Assert.Equal(ExitCodes.SchemaMismatch, code);
        Assert.Contains("newer schema", error, StringComparison.Ordinal);

        var otherProvider = archive + ".other" + BackupArchive.FileExtension;
        File.Copy(archive, otherProvider);
        var other = kind == DatabaseKind.Postgres ? DatabaseKind.Sqlite : DatabaseKind.Postgres;
        await RewriteManifestAsync(otherProvider, m => m["provider"] = other.Name());
        (code, _, error) = await DbAsync(db, "restore", otherProvider);
        Assert.Equal(ExitCodes.Config, code);
        Assert.Contains("provider", error, StringComparison.Ordinal);

        // Nichts angefasst: keine Marke, kein pre-restore-Archiv, die DB startet.
        Assert.Null(await ReadMarkerAsync(db));
        Assert.Empty(BackupService.List(BackupDirectory(db), BackupArchiveKind.PreRestore));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Encrypted_archives_need_the_passphrase_and_an_unchanged_manifest(DatabaseKind kind)
    {
        var db = await NewDatabaseAsync(kind);
        var passphraseFile = Path.Combine(db.Root, "passphrase");
        await File.WriteAllTextAsync(passphraseFile, "right horse battery\n", Ct);
        (string, string?)[] encrypted = [("Backup:Passphrase_FILE", passphraseFile)];
        await (await StartOkAsync(db)).DisposeAsync();
        var archive = await BackupAsync(db, encrypted);
        Assert.True((await BackupArchive.ReadManifestAsync(archive, Ct)).Encrypted);

        var wrongFile = Path.Combine(db.Root, "wrong");
        await File.WriteAllTextAsync(wrongFile, "wrong", Ct);
        var (code, _, error) = await DbAsync(db, "restore", archive, "--passphrase-file", wrongFile);
        Assert.Equal(BackupExitCodes.RestoreFailed, code);
        Assert.Contains("wrong passphrase", error, StringComparison.Ordinal);

        (code, _, error) = await DbAsync(db, "restore", archive);
        Assert.Equal(BackupExitCodes.RestoreFailed, code);
        Assert.Contains("encrypted", error, StringComparison.Ordinal);

        var changed = archive + ".changed" + BackupArchive.FileExtension;
        File.Copy(archive, changed);
        await RewriteManifestAsync(changed, m => m["imageVersion"] = "9.9.9");
        (code, _, error) = await DbAsync(db, "restore", changed, "--passphrase-file", passphraseFile);
        Assert.Equal(BackupExitCodes.RestoreFailed, code);
        Assert.Contains("Cannot decrypt", error, StringComparison.Ordinal);
        Assert.Null(await ReadMarkerAsync(db));

        // Mit der Passphrase aus den Einstellungen; das pre-restore-Archiv ist mit derselben verschlüsselt.
        (code, var output, error) = await DbAsync(db, encrypted, "restore", archive);
        Assert.True(code == ExitCodes.Ok, output + error);
        var preRestore = Assert.Single(BackupService.List(BackupDirectory(db), BackupArchiveKind.PreRestore));
        Assert.True((await BackupArchive.ReadManifestAsync(preRestore, Ct)).Encrypted);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Unfinished_restore_blocks_start_and_commands_until_restore_runs_again(DatabaseKind kind)
    {
        var db = await NewDatabaseAsync(kind);
        await (await StartOkAsync(db)).DisposeAsync();
        var archive = await BackupAsync(db);

        // Abbruch nach dem Einspielen, vor Schlüsseltausch und Ready: die Marke bleibt InProgress.
        var backup = Provider(db).CreateBackup();
        var dump = Path.Combine(db.Root, backup.DumpFileName);
        await backup.DumpAsync(dump, Ct);
        await using (var staged = await backup.StageRestoreAsync(dump,
            new RestoreMarker(RestoreMarkerState.InProgress, DateTimeOffset.UtcNow, false, "pre-restore-x.snugshelf-backup", DateTimeOffset.UtcNow), Ct))
            await staged.CommitAsync(Ct);

        await using (var host = await StartAsync(db))
        {
            Assert.Equal(BackupExitCodes.RestoreInProgress, host.ExitCode);
            Assert.Contains("pre-restore-x.snugshelf-backup", host.Messages, StringComparison.Ordinal);
        }
        Assert.Equal(BackupExitCodes.RestoreInProgress, (await DbAsync(db, "backup")).Code);
        Assert.Equal(BackupExitCodes.RestoreInProgress, (await DbAsync(db, "upgrade")).Code);

        // Ein erneuter Restore bringt es zu Ende und übernimmt das pre-restore-Archiv der alten Marke.
        await RestoreOkAsync(db, archive);
        Assert.Empty(BackupService.List(BackupDirectory(db), BackupArchiveKind.PreRestore));
        Assert.Equal("pre-restore-x.snugshelf-backup", (await ReadMarkerAsync(db))!.PreRestoreArchive);
        await (await StartOkAsync(db)).DisposeAsync();
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Backup_of_an_unfinished_restore_leaves_the_marker_out_and_records_data_as_of(DatabaseKind kind)
    {
        var db = await NewDatabaseAsync(kind);
        await (await StartOkAsync(db)).DisposeAsync();
        var archive = await BackupAsync(db);
        var original = await BackupArchive.ReadManifestAsync(archive, Ct);
        await RestoreOkAsync(db, archive);

        var (code, output, error) = await DbAsync(db, "backup");
        Assert.True(code == ExitCodes.Ok, error);
        Assert.Contains("not been finished", error, StringComparison.Ordinal);
        var second = output.Split("Backup written to ")[1].Trim();
        var manifest = await BackupArchive.ReadManifestAsync(second, Ct);
        Assert.NotNull(manifest.DataAsOf);
        Assert.Equal(original.CreatedAt, manifest.DataAsOf.Value, TimeSpan.FromMilliseconds(1));

        // Das Archiv trägt keine Marke: Eine leere Ziel-DB bekommt nur die des neuen Restores, ArchivedAt = dataAsOf.
        // Empty: a restore into a database without schema of a fresh install.
        var target = await NewDatabaseAsync(kind, empty: true);
        await RestoreOkAsync(target, second, "--keep-logins");
        var marker = await ReadMarkerAsync(target);
        Assert.True(marker!.KeepLogins);
        Assert.Null(marker.PreRestoreArchive);
        Assert.Equal(original.CreatedAt, marker.ArchivedAt, TimeSpan.FromMilliseconds(1));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Start_and_db_upgrade_back_up_before_migrating_an_existing_schema(DatabaseKind kind)
    {
        // Empty: the first start of a database without schema must not back up (GAP-5).
        var db = await NewDatabaseAsync(kind, empty: true);

        // Neue DB ohne Schema: kein Backup (GAP-5).
        await (await StartOkAsync(db)).DisposeAsync();
        Assert.Empty(BackupService.List(BackupDirectory(db), BackupArchiveKind.Backup));

        var previous = await RollBackOneMigrationAsync(db);
        await (await StartOkAsync(db)).DisposeAsync();
        var archive = Assert.Single(BackupService.List(BackupDirectory(db), BackupArchiveKind.Backup));
        Assert.Equal(previous, (await BackupArchive.ReadManifestAsync(archive, Ct)).LastMigration);

        // Backup scheitert (Backup:Path ist eine Datei): Start bricht ab, nichts migriert.
        await RollBackOneMigrationAsync(db);
        var blocked = Path.Combine(db.Root, "not-a-directory");
        await File.WriteAllTextAsync(blocked, "x", Ct);
        await using (var host = await StartAsync(db, ("Backup:Path", blocked)))
        {
            Assert.Equal(BackupExitCodes.BackupFailed, host.ExitCode);
            Assert.Contains("--no-backup", host.Messages, StringComparison.Ordinal);
        }
        await using (var context = await ContextAsync(db))
            Assert.Equal(previous, (await context.Database.GetAppliedMigrationsAsync(Ct)).Last());

        var (code, _, error) = await DbAsync(db, [("Backup:Path", blocked)], "upgrade");
        Assert.Equal(BackupExitCodes.BackupFailed, code);
        (code, _, error) = await DbAsync(db, [("Backup:Path", blocked)], "upgrade", "--no-backup");
        Assert.True(code == ExitCodes.Ok, error);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Backup_job_writes_archives_and_keeps_backup_keep_count(DatabaseKind kind)
    {
        var db = await NewDatabaseAsync(kind);
        await using var host = await StartOkAsync(db, ("Backup:KeepCount", "2"));
        var scheduler = host.Services.GetRequiredService<IJobScheduler>();
        for (var i = 0; i < 3; i++)
        {
            var id = (await scheduler.EnqueueAsync(new JobRequest(JobKinds.Backup), Ct)).JobId;
            var job = await WaitForEndAsync(db, id);
            Assert.True(job.State == JobState.Succeeded, job.Error);
        }
        Assert.Equal(2, BackupService.List(BackupDirectory(db), BackupArchiveKind.Backup).Count);
    }

    /// <summary>Setzt die DB auf die vorletzte Migration zurück (eine ausstehende Migration für den nächsten Start).</summary>
    private static async Task<string> RollBackOneMigrationAsync(TestDatabase db)
    {
        await using var context = await ContextAsync(db);
        var all = context.Database.GetMigrations().ToList();
        await context.GetService<IMigrator>().MigrateAsync(all[^2], cancellationToken: Ct);
        return all[^2];
    }

    private static async Task<long> GenerationAsync(TestDatabase db, string name)
    {
        await using var context = await ContextAsync(db);
        return await context.Users.Where(u => u.Name == name).Select(u => u.TokenGeneration).SingleAsync(Ct);
    }

    private static async Task<Job> WaitForEndAsync(TestDatabase db, Guid id)
    {
        var deadline = DateTime.UtcNow + TimeSpan.FromSeconds(120);
        while (true)
        {
            await using (var context = await ContextAsync(db))
            {
                var job = await context.Jobs.AsNoTracking().SingleAsync(j => j.Id == id, Ct);
                if (job.State is JobState.Succeeded or JobState.Failed or JobState.Interrupted)
                    return job;
            }
            Assert.True(DateTime.UtcNow < deadline, "backup job did not finish");
            await Task.Delay(100, Ct);
        }
    }

    private sealed class RecordingFollowUpStep : IRestoreFollowUpStep
    {
        public string Name => "recorded";

        public int Order => 10;

        public int Runs { get; private set; }

        public bool KeepLogins { get; private set; }

        public bool SawTransaction { get; private set; }

        public bool Committed { get; private set; }

        public Task<RestoreFollowUpStepResult> RunAsync(SnugshelfDbContext db, RestoreFollowUpContext context, CancellationToken cancellationToken)
        {
            Runs++;
            KeepLogins = context.KeepLogins;
            SawTransaction = db.Database.CurrentTransaction is not null;
            return Task.FromResult(new RestoreFollowUpStepResult(7, new AfterCommit(() => Committed = true)));
        }
    }

    private sealed class RecordingStartupStep : IStartupStep
    {
        public int Slot => StartupSlots.Sessions;

        public string Name => "recorded";

        public int Runs { get; private set; }

        public Task RunAsync(CancellationToken cancellationToken)
        {
            Runs++;
            return Task.CompletedTask;
        }
    }
}
