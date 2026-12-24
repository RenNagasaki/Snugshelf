using System.Globalization;
using Snugshelf.Core.Configuration;
using Snugshelf.Core.Data;
using Snugshelf.Data;
using Snugshelf.Data.Backup;
using Snugshelf.Server.Addons.Loading;
using Snugshelf.Server.Api;
using Snugshelf.Server.Avatars;
using Snugshelf.Server.Keys;

namespace Snugshelf.Server.Backup;

/// <summary>Ergebnis eines Backups. <see cref="Warning"/> ist gesetzt, wenn die DB eine nicht abgearbeitete Restore-Marke trug (E-7).</summary>
public sealed record BackupResult(string Path, BackupManifest Manifest, string? Warning);

/// <summary>
/// Erzeugt Archive (DATABASE.md „Backup und Restore“, D55): Backup-Job, <c>db backup</c>, Backup vor jeder Migration
/// und das <c>pre-restore</c>-Archiv nutzen dieselbe Logik. DB-Dump über <see cref="IDatabaseBackup"/>, dazu
/// <c>/config/keys</c> unter dem Lock <c>keys</c> (Rang 70), <c>/config/avatars</c> (D155) und <c>/config/addons</c> (M8, streamed:
/// the install commit takes <c>backup</c> first, which the job holds), in ein Archiv mit Manifest, verschlüsselt mit
/// <c>Backup:Passphrase_FILE</c>. Prüft den Schema-Stand nicht (das tun Start und CLI vorher, beim <c>pre-restore</c>
/// gerade nicht). Erst in eine temporäre Datei, dann <c>rename</c>, danach Rotation.
/// </summary>
public sealed class BackupService(
    IDatabaseProvider provider,
    DatabaseMigrator migrator,
    IJobLock locks,
    SnugshelfSettings settings,
    ISystemInfo systemInfo,
    TimeProvider time)
{
    /// <summary>D55: so viele <c>pre-restore</c>-Archive bleiben, fest, außerhalb von <c>Backup:KeepCount</c>.</summary>
    public const int PreRestoreKeepCount = 3;

    public const string BackupPrefix = "backup-";
    public const string PreRestorePrefix = "pre-restore-";

    private const string WorkPrefix = ".work-";

    public string BackupDirectory => settings.Backup.Path;

    /// <summary>Kopie des Key-Rings und der eigenen Schlüsseldateien, wie sie das Archiv aufnimmt.</summary>
    public string KeysDirectory => KeyFiles.DirectoryFor(settings.Paths.Config);

    /// <summary>The avatar folder (D155): user avatars, invitation presets and the server logo.</summary>
    public string AvatarsDirectory => Path.Combine(settings.Paths.Config, AvatarStore.FolderName);

    /// <summary>The installed addons (M8): archived only once the database has applied <see cref="AddonInstallationMigration"/>.</summary>
    public string AddonsDirectory => AddonLoader.AddonsRoot(settings);

    /// <summary>
    /// Suffix of the migration id that introduced addon installation. A backup of a database before it (the backup before
    /// that migration) leaves <c>addons/</c> out, so the previous image can still restore it.
    /// </summary>
    public const string AddonInstallationMigration = "_AddonInstallation";

    internal static bool HasAddonInstallation(IReadOnlyList<string> appliedMigrations) =>
        appliedMigrations.Any(id => id.EndsWith(AddonInstallationMigration, StringComparison.Ordinal));

    public async Task<BackupResult> CreateAsync(BackupArchiveKind kind, CancellationToken cancellationToken)
    {
        var backup = provider.CreateBackup();
        var directory = EnsureDirectory(BackupDirectory);
        var state = await migrator.GetStateAsync(cancellationToken).ConfigureAwait(false);
        var marker = await backup.ReadMarkerAsync(cancellationToken).ConfigureAwait(false);
        string? warning = null;
        DateTimeOffset? dataAsOf = null;
        if (marker is { State: RestoreMarkerState.Ready })
        {
            dataAsOf = marker.ArchivedAt;
            warning = "The database holds a restore that has not been finished by a server start. This archive contains it without "
                + $"the restore marker: its data are as of {marker.ArchivedAt:u}, older than the archive time.";
        }

        var now = time.GetUtcNow();
        var work = System.IO.Directory.CreateDirectory(Path.Combine(directory, WorkPrefix + Guid.NewGuid().ToString("N"))).FullName;
        try
        {
            var dumpFile = Path.Combine(work, backup.DumpFileName);
            await backup.DumpAsync(dumpFile, cancellationToken).ConfigureAwait(false);

            var keysCopy = Path.Combine(work, BackupArchive.KeysFolder);
            await using (await locks.AcquireAsync(JobLockKeys.Keys, cancellationToken).ConfigureAwait(false))
                CopyKeys(KeysDirectory, keysCopy);
            var avatarsCopy = Path.Combine(work, BackupArchive.AvatarsFolder);
            CopyAvatars(AvatarsDirectory, avatarsCopy);

            var passphrase = string.IsNullOrEmpty(settings.Backup.Passphrase) ? null : settings.Backup.Passphrase;
            var manifest = new BackupManifest(
                BackupArchive.FormatVersion,
                kind == BackupArchiveKind.PreRestore ? "pre-restore" : "backup",
                provider.Kind.Name(),
                state.Applied.Count > 0 ? state.Applied[^1] : null,
                state.Applied,
                systemInfo.Get().Version,
                now,
                dataAsOf,
                passphrase is not null,
                backup.DumpFileName,
                HasAddonInstallation(state.Applied));

            var target = UniqueName(directory, (kind == BackupArchiveKind.PreRestore ? PreRestorePrefix : BackupPrefix)
                + now.UtcDateTime.ToString("yyyyMMdd'T'HHmmssfff'Z'", CultureInfo.InvariantCulture));
            var partial = Path.Combine(work, "archive.partial");
            await using (var stream = CreatePrivateFile(partial))
            {
                await BackupArchive.WriteAsync(stream, manifest, dumpFile, keysCopy, avatarsCopy, AddonsDirectory, passphrase, null, cancellationToken).ConfigureAwait(false);
                stream.Flush(flushToDisk: true);
            }
            File.Move(partial, target);
            Rotate(directory, kind);
            return new BackupResult(target, manifest, warning);
        }
        finally
        {
            TryDeleteDirectory(work);
        }
    }

    /// <summary>Archive einer Art, neueste zuerst (der Zeitstempel im Namen sortiert).</summary>
    public static IReadOnlyList<string> List(string directory, BackupArchiveKind kind)
    {
        if (!System.IO.Directory.Exists(directory))
            return [];
        var prefix = kind == BackupArchiveKind.PreRestore ? PreRestorePrefix : BackupPrefix;
        return System.IO.Directory.EnumerateFiles(directory, prefix + "*" + BackupArchive.FileExtension)
            .OrderByDescending(Path.GetFileName, StringComparer.Ordinal)
            .ToList();
    }

    private void Rotate(string directory, BackupArchiveKind kind)
    {
        var keep = kind == BackupArchiveKind.PreRestore ? PreRestoreKeepCount : settings.Backup.KeepCount;
        foreach (var old in List(directory, kind).Skip(keep))
            File.Delete(old);
    }

    private static string UniqueName(string directory, string stem)
    {
        var path = Path.Combine(directory, stem + BackupArchive.FileExtension);
        for (var i = 1; File.Exists(path); i++)
            path = Path.Combine(directory, $"{stem}-{i}{BackupArchive.FileExtension}");
        return path;
    }

    /// <summary>Nur flache Dateien, ohne Reste abgebrochener Schreibvorgänge (<see cref="AtomicFile.TempSuffix"/>).</summary>
    internal static void CopyKeys(string source, string target)
    {
        EnsureDirectory(target);
        if (!System.IO.Directory.Exists(source))
            return;
        foreach (var file in System.IO.Directory.EnumerateFiles(source))
        {
            if (file.EndsWith(AtomicFile.TempSuffix, StringComparison.Ordinal))
                continue;
            var destination = Path.Combine(target, Path.GetFileName(file));
            File.Copy(file, destination, overwrite: true);
            if (!OperatingSystem.IsWindows())
                File.SetUnixFileMode(destination, UnixFileMode.UserRead | UnixFileMode.UserWrite);
        }
    }

    /// <summary>
    /// Stored avatar files only: names starting with a dot are uploads in progress. Without a lock, so a file replaced
    /// meanwhile is skipped; the archive then holds the rows' state up to one upload behind, which the orphan step tolerates.
    /// </summary>
    internal static void CopyAvatars(string source, string target)
    {
        EnsureDirectory(target);
        if (!System.IO.Directory.Exists(source))
            return;
        foreach (var file in System.IO.Directory.EnumerateFiles(source))
        {
            if (Path.GetFileName(file).StartsWith(AvatarFileNames.TempPrefix, StringComparison.Ordinal))
                continue;
            try
            {
                File.Copy(file, Path.Combine(target, Path.GetFileName(file)), overwrite: true);
            }
            catch (FileNotFoundException)
            {
            }
        }
    }

    internal static string EnsureDirectory(string path)
    {
        var info = OperatingSystem.IsWindows()
            ? System.IO.Directory.CreateDirectory(path)
            : System.IO.Directory.CreateDirectory(path, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        return info.FullName;
    }

    private static FileStream CreatePrivateFile(string path)
    {
        var options = new FileStreamOptions { Mode = FileMode.CreateNew, Access = FileAccess.Write, Share = FileShare.None, Options = FileOptions.Asynchronous };
        if (!OperatingSystem.IsWindows())
            options.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
        return new FileStream(path, options);
    }

    internal static void TryDeleteDirectory(string path)
    {
        try
        {
            if (System.IO.Directory.Exists(path))
                System.IO.Directory.Delete(path, recursive: true);
        }
        catch (IOException)
        {
            // Reste in Backup:Path stören nicht, sie beginnen mit einem Punkt und zählen nicht als Archiv.
        }
        catch (UnauthorizedAccessException)
        {
        }
    }
}
