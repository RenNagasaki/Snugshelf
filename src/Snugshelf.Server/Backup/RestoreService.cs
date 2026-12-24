using Microsoft.EntityFrameworkCore;
using Snugshelf.Core.Data;
using Snugshelf.Data;
using Snugshelf.Data.Backup;
using Snugshelf.Server.Addons.Loading;
using Snugshelf.Server.Database;
using Snugshelf.Server.Startup;

namespace Snugshelf.Server.Backup;

/// <param name="Archive">Pfad des Archivs.</param>
/// <param name="KeepLogins"><c>--keep-logins</c>: der Nachlauf widerruft keine Anmeldungen (D52).</param>
/// <param name="NoSafetyBackup"><c>--no-safety-backup</c>: kein <c>pre-restore</c>-Archiv (kaputte DB, D55).</param>
/// <param name="Passphrase">Passphrase des Archivs, falls verschlüsselt.</param>
public sealed record RestoreRequest(string Archive, bool KeepLogins, bool NoSafetyBackup, string? Passphrase);

/// <summary>
/// <c>snugshelf db restore</c> bei gestopptem Server (DATABASE.md „Backup und Restore“, D50, D52, D55), nach den
/// Startschritten 4 bis 6 unter dem Start-Lock: Manifest prüfen (Provider, dem Image unbekannte Migration), Archiv
/// entschlüsseln und entpacken, <c>pre-restore</c>-Archiv, Marke <c>InProgress</c> und Einspielen, Abgleich mit dem
/// Manifest, Schlüssel tauschen, Marke <c>Ready</c>. Den Rest erledigt der erste Start (Startschritt 9).
/// </summary>
public sealed class RestoreService(
    IDatabaseProvider provider,
    IDbContextFactory<SnugshelfDbContext> contexts,
    DatabaseMigrator migrator,
    BackupService backups,
    ProviderLockFile lockFile,
    TimeProvider time,
    IStartupReporter reporter)
{
    public async Task<int> RunAsync(RestoreRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        var backup = provider.CreateBackup();

        BackupManifest manifest;
        try
        {
            manifest = await BackupArchive.ReadManifestAsync(request.Archive, cancellationToken).ConfigureAwait(false);
        }
        catch (BackupArchiveException e)
        {
            reporter.Error(e.Message);
            return BackupExitCodes.RestoreFailed;
        }

        if (!DatabaseKinds.TryParse(manifest.Provider, out var archiveKind) || archiveKind != provider.Kind)
        {
            reporter.Error($"The archive was made with provider '{manifest.Provider}', this installation uses '{provider.Kind.Name()}'. "
                + "An archive only restores into the same provider (D50); switching needs 'snugshelf db migrate'.");
            return ExitCodes.Config;
        }

        IReadOnlyList<string> known;
        await using (var context = await contexts.CreateDbContextAsync(cancellationToken).ConfigureAwait(false))
            known = context.Database.GetMigrations().ToList();
        var unknown = manifest.Migrations.Except(known, StringComparer.Ordinal).ToList();
        if (unknown.Count > 0)
        {
            reporter.Error($"The archive has a newer schema than this version of Snugshelf knows ({string.Join(", ", unknown)}). "
                + "Restore it with the image that made it or a newer one (D50).");
            return ExitCodes.SchemaMismatch;
        }

        var work = Path.Combine(BackupService.EnsureDirectory(backups.BackupDirectory), ".restore-" + Guid.NewGuid().ToString("N"));
        try
        {
            try
            {
                await BackupArchive.ExtractAsync(request.Archive, work, request.Passphrase, cancellationToken).ConfigureAwait(false);
            }
            catch (BackupArchiveException e)
            {
                reporter.Error(e.Message);
                return BackupExitCodes.RestoreFailed;
            }

            // D55: pre-restore-Archiv, außer die DB trägt noch eine Marke (seitdem kein Start), ist leer, oder --no-safety-backup.
            var existing = await backup.ReadMarkerAsync(cancellationToken).ConfigureAwait(false);
            string? preRestore;
            string noArchiveReason;
            if (existing is not null)
            {
                preRestore = existing.PreRestoreArchive;
                noArchiveReason = "the earlier, unfinished restore had none";
                reporter.Info("The database holds an unfinished restore (no start since then): no new pre-restore archive, "
                    + (preRestore is null ? "there was none before either." : $"the earlier one stays: {preRestore}."));
            }
            else if ((await migrator.GetStateAsync(cancellationToken).ConfigureAwait(false)).IsNew)
            {
                preRestore = null;
                noArchiveReason = "the target database was empty";
                reporter.Info("The target database has no Snugshelf schema: no pre-restore archive needed.");
            }
            else if (request.NoSafetyBackup)
            {
                preRestore = null;
                noArchiveReason = "--no-safety-backup was given";
                reporter.Warning("--no-safety-backup: the current state is not saved before the restore.");
            }
            else
            {
                try
                {
                    var safety = await backups.CreateAsync(BackupArchiveKind.PreRestore, cancellationToken).ConfigureAwait(false);
                    preRestore = Path.GetFileName(safety.Path);
                    noArchiveReason = string.Empty;
                    reporter.Info($"Saved the current state as {safety.Path}.");
                }
#pragma warning disable CA1031 // Jeder Fehler der Sicherung bricht vor dem Einspielen ab.
                catch (Exception e)
#pragma warning restore CA1031
                {
                    reporter.Error($"Saving the current state before the restore failed: {e.Message} Nothing was changed. If the current "
                        + "database is broken and not worth saving, repeat with --no-safety-backup.");
                    return BackupExitCodes.RestoreFailed;
                }
            }

            var marker = new RestoreMarker(RestoreMarkerState.InProgress, manifest.DataTimestamp, request.KeepLogins, preRestore, time.GetUtcNow());
            var before = preRestore is null ? $"There is no pre-restore archive ({noArchiveReason})." : $"The state before is in {preRestore}.";
            try
            {
                await using var staged = await backup.StageRestoreAsync(Path.Combine(work, manifest.DumpFile), marker, cancellationToken).ConfigureAwait(false);
                var applied = await staged.ReadAppliedMigrationsAsync(cancellationToken).ConfigureAwait(false);
                if (!applied.SequenceEqual(manifest.Migrations.Order(StringComparer.Ordinal), StringComparer.Ordinal))
                {
                    reporter.Error("The restored migration history does not match the manifest of the archive "
                        + $"(archive: {manifest.LastMigration ?? "none"}, restored: {(applied.Count > 0 ? applied[^1] : "none")}). "
                        + $"The restore stopped. {before}");
                    return BackupExitCodes.RestoreFailed;
                }
                await staged.CommitAsync(cancellationToken).ConfigureAwait(false);
            }
            catch (DatabaseBackupException e)
            {
                reporter.Error($"Restoring the database failed: {e.Message} Repeat 'snugshelf db restore' to finish it. {before}");
                return BackupExitCodes.RestoreFailed;
            }

            // D52: Schlüssel nach dem Abgleich und vor Ready tauschen. Ein Abbruch dazwischen lässt InProgress stehen.
            DirectorySwap.Replace(backups.KeysDirectory, Path.Combine(work, BackupArchive.KeysFolder));
            // An archive from before D155 has no avatars: the current files stay, the orphan step removes unreferenced ones.
            var avatars = Path.Combine(work, BackupArchive.AvatarsFolder);
            if (Directory.Exists(avatars) && Directory.EnumerateFiles(avatars).Any())
                DirectorySwap.Replace(backups.AvatarsDirectory, avatars);
            // Without the flag (an archive written before M8) the installed addons stay as they are.
            if (manifest.Addons)
                DirectorySwap.ReplaceTree(backups.AddonsDirectory, Path.Combine(work, BackupArchive.AddonsFolder), AddonLoader.PackagesFolder);
            await backup.SetMarkerReadyAsync(cancellationToken).ConfigureAwait(false);
            if (lockFile.Read() is null)
                lockFile.Write(provider.Kind);

            reporter.Info($"Restored {Path.GetFileName(request.Archive)} (data as of {manifest.DataTimestamp:u}, schema {manifest.LastMigration ?? "empty"}). "
                + (request.KeepLogins ? "Sign-ins stay valid." : "The next start revokes all sign-ins.") + " " + before);
            reporter.Info("Start the server now: it applies newer migrations and finishes the restore before it opens its port.");
            return ExitCodes.Ok;
        }
        finally
        {
            BackupService.TryDeleteDirectory(work);
        }
    }
}

/// <summary>
/// Ersetzt <c>/config/keys</c> (und <c>/config/avatars</c>, D155) durch den Ordner des Archivs: neuer Ordner daneben, dann
/// <c>rename</c> (D52). Zwischen den zwei <c>rename</c>s fehlt der Ordner kurz, die Marke steht dann noch auf
/// <c>InProgress</c>, ein erneuter <c>db restore</c> holt den Tausch nach.
/// </summary>
public static class DirectorySwap
{
    public static void Replace(string directory, string source) => Swap(directory, incoming => BackupService.CopyKeys(source, incoming), kept: null);

    /// <summary>
    /// Like <see cref="Replace"/> for a nested tree (<c>/config/addons</c>, M8). The current subfolder <paramref name="kept"/>
    /// moves into the new tree; an interrupted swap leaves it in the old tree, where the next swap picks it up again.
    /// </summary>
    public static void ReplaceTree(string directory, string source, string kept) =>
        Swap(directory, incoming => CopyTree(source, incoming, kept), kept);

    private static void Swap(string directory, Action<string> fill, string? kept)
    {
        var full = Path.GetFullPath(directory).TrimEnd(Path.DirectorySeparatorChar);
        var incoming = full + ".restore-new";
        var outgoing = full + ".restore-old";
        if (kept is not null)
            MoveKept(outgoing, full, kept);
        BackupService.TryDeleteDirectory(incoming);
        fill(incoming);
        if (Directory.Exists(full))
        {
            BackupService.TryDeleteDirectory(outgoing);
            Directory.Move(full, outgoing);
        }
        Directory.Move(incoming, full);
        if (kept is not null)
            MoveKept(outgoing, full, kept);
        BackupService.TryDeleteDirectory(outgoing);
    }

    private static void MoveKept(string from, string to, string kept)
    {
        var source = Path.Combine(from, kept);
        var target = Path.Combine(to, kept);
        if (!Directory.Exists(source) || Directory.Exists(target))
            return;
        Directory.CreateDirectory(to);
        Directory.Move(source, target);
    }

    private static void CopyTree(string source, string target, string skipped)
    {
        BackupService.EnsureDirectory(target);
        if (!Directory.Exists(source))
            return;
        foreach (var folder in Directory.EnumerateDirectories(source, "*", SearchOption.AllDirectories))
            Directory.CreateDirectory(Path.Combine(target, Path.GetRelativePath(source, folder)));
        foreach (var file in Directory.EnumerateFiles(source, "*", SearchOption.AllDirectories))
            File.Copy(file, Path.Combine(target, Path.GetRelativePath(source, file)));
        BackupService.TryDeleteDirectory(Path.Combine(target, skipped));
    }
}
