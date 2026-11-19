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
    /// <summary>Unterbefehle, die erst spätere Schritte bringen (keys: T12).</summary>
    private static readonly string[] NotYetAvailable = ["keys"];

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

        if (command is "help")
        {
            await output.WriteLineAsync(Usage).ConfigureAwait(false);
            return ExitCodes.Ok;
        }

        if (NotYetAvailable.Contains(command, StringComparer.Ordinal))
        {
            await error.WriteLineAsync($"snugshelf {command}: not available in this version yet.").ConfigureAwait(false);
            return ExitCodes.Usage;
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
          db upgrade    Apply pending database migrations while the server is stopped.
          admin reset-password <user>
                        Emergency access: print a one-time reset code (valid 1 h), also while the server runs.
          admin list    List the admins.
          help          Show this text.
        """;
}
