using Microsoft.Extensions.Configuration;
using Snugshelf.Data;
using Snugshelf.Server.Configuration;
using Snugshelf.Server.Database;
using Snugshelf.Server.Startup;

namespace Snugshelf.Server.Cli;

/// <summary>
/// <c>snugshelf db …</c> (D50, D55, D58). In M0 nur <c>upgrade</c>: migriert bei gestopptem Server (Start-Lock), für
/// <c>Database:AutoMigrate=false</c>. Ohne Backup bis M1 (D58). <c>backup</c>, <c>restore</c> (M1) und <c>migrate</c> (M5) folgen.
/// </summary>
public static class DbCommand
{
    private static readonly string[] Later = ["backup", "restore", "migrate"];

    public static async Task<int> RunAsync(IReadOnlyList<string> args, IConfiguration configuration, TextWriter output, TextWriter error, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(args);
        ArgumentNullException.ThrowIfNull(error);
        var sub = args.Count > 0 ? args[0] : null;
        if (sub == "upgrade")
            return await CliDatabase.RunAsync(configuration, DatabaseStartupMode.Upgrade, takeLock: true, output, error, cancellationToken).ConfigureAwait(false);

        if (sub is not null && Later.Contains(sub, StringComparer.Ordinal))
        {
            await error.WriteLineAsync($"snugshelf db {sub}: not available in this version yet.").ConfigureAwait(false);
            return ExitCodes.Usage;
        }

        await error.WriteLineAsync(Usage).ConfigureAwait(false);
        return ExitCodes.Usage;
    }

    private const string Usage =
        """
        Usage: snugshelf db <command>

          upgrade   Apply pending database migrations while the server is stopped (for Database:AutoMigrate=false).
        """;
}

/// <summary>
/// Öffnet die DB für einen CLI-Befehl mit denselben Prüfungen wie der Start (Schritte 4 bis 6 und 8, D50): Befehle für
/// den gestoppten Server holen den Start-Lock, alle außer <c>db upgrade</c> brechen bei abweichendem Schema ab.
/// <paramref name="body"/> läuft nur nach erfolgreicher Prüfung und noch unter dem Lock.
/// </summary>
public static class CliDatabase
{
    public static async Task<int> RunAsync(
        IConfiguration configuration,
        DatabaseStartupMode mode,
        bool takeLock,
        TextWriter output,
        TextWriter error,
        CancellationToken cancellationToken = default,
        Func<IDatabaseProvider, SnugshelfDbContextFactory, Task<int>>? body = null)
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

        var provider = DatabaseProviders.Create(settings.Settings!.Database);
        var contexts = new SnugshelfDbContextFactory(provider);
        await using var instanceLock = provider.CreateInstanceLock();
        var startup = new DatabaseStartup(
            provider,
            instanceLock,
            new DatabaseMigrator(contexts, TimeProvider.System),
            new ProviderLockFile(settings.Settings.Paths.Config),
            new TextWriterStartupReporter(output, error));

        var code = await startup.RunAsync(mode, takeLock, cancellationToken).ConfigureAwait(false);
        if (code != ExitCodes.Ok)
            return code;
        if (mode == DatabaseStartupMode.Upgrade)
            await output.WriteLineAsync("Database is up to date.").ConfigureAwait(false);
        return body is null ? ExitCodes.Ok : await body(provider, contexts).ConfigureAwait(false);
    }
}
