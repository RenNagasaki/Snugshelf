using Microsoft.Extensions.Configuration;
using Snugshelf.Server.Configuration;
using Snugshelf.Server.Startup;

namespace Snugshelf.Server.Cli;

/// <summary>
/// Startschritt 0 (ARCHITECTURE §9, D41): CLI-Unterbefehle zweigen ab, bevor ein Host entsteht. Sie führen keine
/// Migration aus, holen keinen Start-Lock, schreiben kein Setup-Token und prüfen keine Ordner.
/// </summary>
public static class CliDispatcher
{
    /// <summary>Ein erstes Argument ohne führenden Bindestrich ist ein Unterbefehl, sonst startet der Server.</summary>
    public static bool IsCommand(IReadOnlyList<string> args)
    {
        ArgumentNullException.ThrowIfNull(args);
        return args.Count > 0 && !args[0].StartsWith('-');
    }

    public static async Task<int> RunAsync(IReadOnlyList<string> args, TextWriter output, TextWriter error, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(args);
        ArgumentNullException.ThrowIfNull(output);
        ArgumentNullException.ThrowIfNull(error);

        var command = args[0];
        if (command == "healthcheck")
        {
            var configuration = new ConfigurationBuilder().AddSnugshelfSources().Build();
            return await HealthcheckCommand.RunAsync(configuration, output, error, cancellationToken).ConfigureAwait(false);
        }

        if (command == "db")
        {
            var configuration = new ConfigurationBuilder().AddSnugshelfSources().Build();
            return await DbCommand.RunAsync([.. args.Skip(1)], configuration, output, error, cancellationToken).ConfigureAwait(false);
        }

        if (command == "admin")
        {
            var configuration = new ConfigurationBuilder().AddSnugshelfSources().Build();
            return await AdminCommand.RunAsync([.. args.Skip(1)], configuration, output, error, cancellationToken).ConfigureAwait(false);
        }

        if (command == "keys")
        {
            var configuration = new ConfigurationBuilder().AddSnugshelfSources().Build();
            return await KeysCommand.RunAsync([.. args.Skip(1)], configuration, output, error, cancellationToken).ConfigureAwait(false);
        }

        if (command == "addons")
        {
            return await AddonsCommand.RunAsync([.. args.Skip(1)], output, error, cancellationToken).ConfigureAwait(false);
        }

        if (command is "help")
        {
            await output.WriteLineAsync(Usage).ConfigureAwait(false);
            return ExitCodes.Ok;
        }

        await error.WriteLineAsync($"snugshelf: unknown command '{command}'.").ConfigureAwait(false);
        await error.WriteLineAsync(Usage).ConfigureAwait(false);
        return ExitCodes.Usage;
    }

    private const string Usage =
        """
        Usage: snugshelf [command]

        Without a command the server starts.

        Commands:
          healthcheck   Ask the running server on this machine for /health/live (exit 0 = healthy).
          db upgrade [--no-backup]
                        Apply pending database migrations while the server is stopped (takes a backup first).
          db backup     Write a backup archive (database and /config/keys) while the server is stopped.
          db restore <archive> [--keep-logins] [--no-safety-backup] [--passphrase-file <file>]
                        Restore an archive while the server is stopped (saves the current state first).
          admin reset-password <user>
                        Emergency access: print a one-time reset code (valid 1 h), also while the server runs.
          admin list    List the admins.
          keys rotate --now [--keep-logins]
                        Replace the signing keys immediately while the server is stopped (ends all sign-ins
                        unless --keep-logins).
          addons keygen --private <file> --public <file>
                        Write a new Ed25519 key pair for signing addon packages.
          addons public-key <private file> --out <file>
                        Write the public half of a private signing key.
          addons pack <folder> --key <private file> --out <file>
                        Sign an addon folder into a .snugaddon package.
          addons fingerprint <public file>
                        Print the fingerprint of a public key.
          help          Show this text.
        """;
}
