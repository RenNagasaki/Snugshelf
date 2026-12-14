using Microsoft.Extensions.Configuration;
using Snugshelf.Core.Configuration;
using Snugshelf.Core.Data;
using Snugshelf.Data;
using Snugshelf.Server.Api;
using Snugshelf.Server.Backup;
using Snugshelf.Server.Configuration;
using Snugshelf.Server.Database;
using Snugshelf.Server.Startup;

namespace Snugshelf.Server.Cli;

/// <summary>
/// <c>snugshelf db …</c> (D50, D52, D55) bei gestopptem Server (Start-Lock): <c>upgrade</c> migriert (vorher Backup,
/// <c>--no-backup</c> ohne), <c>backup</c> zieht ein Archiv wie der Job, <c>restore</c> spielt eins ein (Nachlauf beim
/// ersten Start). <c>migrate</c> folgt mit M5.
/// </summary>
public static class DbCommand
{
    /// <param name="providers">Nur für Tests: Provider aus den Einstellungen (Standard <see cref="DatabaseProviders.Create"/>).</param>
    /// <param name="readPassphrase">Fragt die Passphrase eines verschlüsselten Archivs ab, Standard: Konsole ohne Echo.</param>
    public static async Task<int> RunAsync(
        IReadOnlyList<string> args,
        IConfiguration configuration,
        TextWriter output,
        TextWriter error,
        CancellationToken cancellationToken = default,
        Func<DatabaseSettings, IDatabaseProvider>? providers = null,
        Func<string?>? readPassphrase = null)
    {
        ArgumentNullException.ThrowIfNull(args);
        ArgumentNullException.ThrowIfNull(error);
        var sub = args.Count > 0 ? args[0] : null;
        var rest = args.Skip(1).ToList();
        switch (sub)
        {
            case "upgrade" when rest.All(a => a == "--no-backup"):
                return await CliDatabase.RunAsync(configuration, DatabaseStartupMode.Upgrade, takeLock: true, output, error, cancellationToken,
                    body: null, providers: providers, backupBeforeMigration: !rest.Contains("--no-backup")).ConfigureAwait(false);
            case "backup" when rest.Count == 0:
                return await CliDatabase.RunAsync(configuration, DatabaseStartupMode.Command, takeLock: true, output, error, cancellationToken,
                    async cli =>
                    {
                        var result = await cli.Backups.CreateAsync(BackupArchiveKind.Backup, cancellationToken).ConfigureAwait(false);
                        if (result.Warning is not null)
                            await error.WriteLineAsync("warning: " + result.Warning).ConfigureAwait(false);
                        await output.WriteLineAsync($"Backup written to {result.Path}").ConfigureAwait(false);
                        return ExitCodes.Ok;
                    }, providers).ConfigureAwait(false);
            case "restore" when ParseRestore(rest) is { } restore:
                return await CliDatabase.RunAsync(configuration, DatabaseStartupMode.Restore, takeLock: true, output, error, cancellationToken,
                    async cli =>
                    {
                        string? passphrase = null;
                        if (restore.PassphraseFile is { } file)
                        {
                            if (!File.Exists(file))
                            {
                                await error.WriteLineAsync($"error: passphrase file {file} not found.").ConfigureAwait(false);
                                return ExitCodes.Usage;
                            }
                            passphrase = (await File.ReadAllTextAsync(file, cancellationToken).ConfigureAwait(false)).TrimEnd('\r', '\n');
                        }
                        else if (!string.IsNullOrEmpty(cli.Settings.Backup.Passphrase))
                        {
                            passphrase = cli.Settings.Backup.Passphrase;
                        }
                        else if ((await BackupArchive.ReadManifestAsync(restore.Archive, cancellationToken).ConfigureAwait(false)).Encrypted)
                        {
                            passphrase = (readPassphrase ?? ReadPassphraseFromConsole)();
                        }
                        return await cli.Restore(output, error).RunAsync(
                            new RestoreRequest(restore.Archive, restore.KeepLogins, restore.NoSafetyBackup, passphrase), cancellationToken).ConfigureAwait(false);
                    }, providers).ConfigureAwait(false);
            case "rebuild-playcounts" when rest.Count == 0:
                return await DbRebuildPlayCountsCommand.RunAsync(configuration, output, error, cancellationToken, providers).ConfigureAwait(false);
            case "restore":
                await error.WriteLineAsync("snugshelf db restore: give exactly one archive and only known options.").ConfigureAwait(false);
                await error.WriteLineAsync(Usage).ConfigureAwait(false);
                return ExitCodes.Usage;
            case "migrate":
                await error.WriteLineAsync("snugshelf db migrate: not available in this version yet.").ConfigureAwait(false);
                return ExitCodes.Usage;
            default:
                await error.WriteLineAsync(Usage).ConfigureAwait(false);
                return ExitCodes.Usage;
        }
    }

    private sealed record RestoreOptions(string Archive, bool KeepLogins, bool NoSafetyBackup, string? PassphraseFile);

    private static RestoreOptions? ParseRestore(IReadOnlyList<string> args)
    {
        string? archive = null;
        string? passphraseFile = null;
        bool keepLogins = false, noSafetyBackup = false;
        for (var i = 0; i < args.Count; i++)
        {
            switch (args[i])
            {
                case "--keep-logins":
                    keepLogins = true;
                    break;
                case "--no-safety-backup":
                    noSafetyBackup = true;
                    break;
                case "--passphrase-file" when i + 1 < args.Count:
                    passphraseFile = args[++i];
                    break;
                case var value when !value.StartsWith('-') && archive is null:
                    archive = value;
                    break;
                default:
                    return null;
            }
        }
        return archive is null ? null : new RestoreOptions(archive, keepLogins, noSafetyBackup, passphraseFile);
    }

    /// <summary>Ohne Echo, wenn ein Terminal dran hängt, sonst eine Zeile von stdin (z. B. aus einer Pipe).</summary>
    private static string? ReadPassphraseFromConsole()
    {
        if (Console.IsInputRedirected)
            return Console.In.ReadLine();
        Console.Error.Write("Passphrase of the archive: ");
        var text = new System.Text.StringBuilder();
        while (true)
        {
            var key = Console.ReadKey(intercept: true);
            if (key.Key == ConsoleKey.Enter)
                break;
            if (key.Key == ConsoleKey.Backspace)
            {
                if (text.Length > 0)
                    text.Length--;
                continue;
            }
            text.Append(key.KeyChar);
        }
        Console.Error.WriteLine();
        return text.ToString();
    }

    private const string Usage =
        """
        Usage: snugshelf db <command>

          upgrade [--no-backup]
                    Apply pending database migrations while the server is stopped (for Database:AutoMigrate=false).
                    Takes a backup first, like the server start does.
          rebuild-playcounts
                    Rebuild play counts and last played times of all items while the server is stopped
                    (while it runs, use POST /api/v1/jobs with kind rebuild-playcounts).
          backup    Write a backup archive (database and /config/keys) to Backup:Path while the server is stopped.
          restore <archive> [--keep-logins] [--no-safety-backup] [--passphrase-file <file>]
                    Restore an archive while the server is stopped. Saves the current state first as a pre-restore
                    archive. The next start finishes the restore and revokes all sign-ins (unless --keep-logins).
        """;
}

/// <summary>Was ein CLI-DB-Befehl nach erfolgreicher Prüfung bekommt (unter dem Start-Lock).</summary>
public sealed class CliDatabaseContext(
    IDatabaseProvider provider,
    SnugshelfDbContextFactory contexts,
    DatabaseMigrator migrator,
    SnugshelfSettings settings,
    ProviderLockFile lockFile)
{
    public IDatabaseProvider Provider => provider;

    public SnugshelfDbContextFactory Contexts => contexts;

    public SnugshelfSettings Settings => settings;

    /// <summary>Dieselbe Logik wie der Job (D55). Locks sind in-process, im CLI-Prozess also nur eigene.</summary>
    public BackupService Backups { get; } = new(provider, migrator, new InProcessJobLock(EmptyAddonLockCatalog.Instance), settings, new SystemInfo(), TimeProvider.System);

    public RestoreService Restore(TextWriter output, TextWriter error) =>
        new(provider, contexts, migrator, Backups, lockFile, TimeProvider.System, new TextWriterStartupReporter(output, error));
}

/// <summary>
/// Öffnet die DB für einen CLI-Befehl mit denselben Prüfungen wie der Start (Schritte 4 bis 8, D50): Befehle für
/// den gestoppten Server holen den Start-Lock, alle außer <c>db upgrade</c> brechen bei abweichendem Schema ab, alle
/// außer <c>db restore</c> bei einer Restore-Marke <c>InProgress</c>.
/// <paramref name="body"/> läuft nur nach erfolgreicher Prüfung und noch unter dem Lock.
/// </summary>
public static class CliDatabase
{
    public static Task<int> RunAsync(
        IConfiguration configuration,
        DatabaseStartupMode mode,
        bool takeLock,
        TextWriter output,
        TextWriter error,
        CancellationToken cancellationToken = default,
        Func<IDatabaseProvider, SnugshelfDbContextFactory, Task<int>>? body = null) =>
        RunAsync(configuration, mode, takeLock, output, error, cancellationToken,
            body is null ? null : cli => body(cli.Provider, cli.Contexts));

    public static async Task<int> RunAsync(
        IConfiguration configuration,
        DatabaseStartupMode mode,
        bool takeLock,
        TextWriter output,
        TextWriter error,
        CancellationToken cancellationToken,
        Func<CliDatabaseContext, Task<int>>? body,
        Func<DatabaseSettings, IDatabaseProvider>? providers = null,
        bool backupBeforeMigration = true)
    {
        ArgumentNullException.ThrowIfNull(configuration);
        ArgumentNullException.ThrowIfNull(output);
        ArgumentNullException.ThrowIfNull(error);

        var settings = SettingsLoader.Load(configuration);
        if (!settings.IsValid)
        {
            foreach (var e in settings.Errors)
                await error.WriteLineAsync("error: " + e).ConfigureAwait(false);
            return ExitCodes.Config;
        }

        var provider = (providers ?? DatabaseProviders.Create)(settings.Settings!.Database);
        var contexts = new SnugshelfDbContextFactory(provider);
        var migrator = new DatabaseMigrator(contexts, TimeProvider.System);
        var lockFile = new ProviderLockFile(settings.Settings.Paths.Config);
        var cli = new CliDatabaseContext(provider, contexts, migrator, settings.Settings, lockFile);
        await using var instanceLock = provider.CreateInstanceLock();
        Func<CancellationToken, Task<string>>? backup = backupBeforeMigration
            ? async ct => (await cli.Backups.CreateAsync(BackupArchiveKind.Backup, ct).ConfigureAwait(false)).Path
            : null;
        var startup = new DatabaseStartup(provider, instanceLock, migrator, lockFile, new TextWriterStartupReporter(output, error), backup);

        var code = await startup.RunAsync(mode, takeLock, cancellationToken).ConfigureAwait(false);
        if (code != ExitCodes.Ok)
            return code;
        if (mode == DatabaseStartupMode.Upgrade)
            await output.WriteLineAsync("Database is up to date.").ConfigureAwait(false);
        return body is null ? ExitCodes.Ok : await body(cli).ConfigureAwait(false);
    }
}
