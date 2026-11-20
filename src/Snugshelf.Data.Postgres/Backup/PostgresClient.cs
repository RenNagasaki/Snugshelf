using System.Diagnostics;
using System.Globalization;
using Npgsql;
using Snugshelf.Data.Backup;

namespace Snugshelf.Data.Postgres.Backup;

/// <summary>
/// Startet <c>pg_dump</c> bzw. <c>pg_restore</c> in der Major-Version des Servers (DATABASE.md „Backup und Restore“):
/// Ein Dump lädt nicht sicher in eine ältere Major-Version, und <c>pg_dump</c> verweigert neuere Server. Ein- und Ausgabe
/// laufen über Streams (Custom-Format über stdin/stdout), Verbindungsdaten über die libpq-Umgebung, nie in der
/// Kommandozeile (dort sähe <c>ps</c> das Passwort).
/// </summary>
public interface IPostgresClient
{
    Task<PostgresToolResult> RunAsync(PostgresToolCall call, CancellationToken cancellationToken);
}

/// <param name="ServerMajor">Major-Version des Servers aus <c>server_version_num</c>.</param>
/// <param name="Tool"><c>pg_dump</c> oder <c>pg_restore</c>.</param>
/// <param name="Environment">libpq-Variablen (<c>PGHOST</c> …), siehe <see cref="PostgresClientEnvironment"/>.</param>
/// <param name="Input">Wird nach stdin kopiert, danach geschlossen.</param>
/// <param name="Output">Bekommt stdout.</param>
public sealed record PostgresToolCall(
    int ServerMajor,
    string Tool,
    IReadOnlyList<string> Arguments,
    IReadOnlyDictionary<string, string> Environment,
    Stream? Input = null,
    Stream? Output = null);

public sealed record PostgresToolResult(int ExitCode, string StandardError);

/// <summary>Die Clients im Image: <c>/usr/lib/postgresql/&lt;major&gt;/bin</c> aus PGDG (nicht über den <c>pg_wrapper</c>).</summary>
public sealed class LocalPostgresClient(string root = LocalPostgresClient.DefaultRoot) : IPostgresClient
{
    public const string DefaultRoot = "/usr/lib/postgresql";

    public static string ToolPath(string root, int major, string tool) =>
        Path.Combine(root, major.ToString(CultureInfo.InvariantCulture), "bin", tool);

    public async Task<PostgresToolResult> RunAsync(PostgresToolCall call, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(call);
        var path = ToolPath(root, call.ServerMajor, call.Tool);
        if (!File.Exists(path))
        {
            throw new DatabaseBackupException($"{call.Tool} for PostgreSQL {call.ServerMajor} is missing ({path}). The Snugshelf image brings "
                + $"the clients of all supported majors ({string.Join(", ", PostgresProvider.SupportedMajors)}); outside the image install "
                + $"postgresql-client-{call.ServerMajor}.");
        }

        var start = new ProcessStartInfo(path)
        {
            RedirectStandardInput = call.Input is not null,
            RedirectStandardOutput = call.Output is not null,
            RedirectStandardError = true,
            UseShellExecute = false,
        };
        foreach (var argument in call.Arguments)
            start.ArgumentList.Add(argument);
        foreach (var (key, value) in call.Environment)
            start.Environment[key] = value;
        return await ProcessRunner.RunAsync(start, call.Input, call.Output, cancellationToken).ConfigureAwait(false);
    }
}

/// <summary>Führt einen Prozess mit gepiptem stdin/stdout aus, stderr gesammelt. Bei Abbruch wird er beendet.</summary>
public static class ProcessRunner
{
    public static async Task<PostgresToolResult> RunAsync(ProcessStartInfo start, Stream? input, Stream? output, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(start);
        using var process = Process.Start(start) ?? throw new DatabaseBackupException($"Cannot start {start.FileName}.");
        try
        {
            var error = process.StandardError.ReadToEndAsync(cancellationToken);
            var copyOut = output is null
                ? Task.CompletedTask
                : process.StandardOutput.BaseStream.CopyToAsync(output, cancellationToken);
            if (input is not null)
            {
                try
                {
                    await input.CopyToAsync(process.StandardInput.BaseStream, cancellationToken).ConfigureAwait(false);
                }
                catch (IOException)
                {
                    // Der Prozess hat stdin vorzeitig geschlossen (z. B. Fehler beim Verbinden), der Exit-Code sagt mehr.
                }
                finally
                {
                    process.StandardInput.Close();
                }
            }
            await copyOut.ConfigureAwait(false);
            var text = await error.ConfigureAwait(false);
            await process.WaitForExitAsync(cancellationToken).ConfigureAwait(false);
            return new PostgresToolResult(process.ExitCode, text);
        }
        catch (OperationCanceledException)
        {
            if (!process.HasExited)
                process.Kill(entireProcessTree: true);
            throw;
        }
    }
}

/// <summary>libpq-Umgebung aus dem Npgsql-Connection-String (Host, Port, DB, User, Passwort, SSL-Modus).</summary>
public static class PostgresClientEnvironment
{
    public static Dictionary<string, string> From(string connectionString, string applicationName)
    {
        var b = new NpgsqlConnectionStringBuilder(connectionString);
        var environment = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["PGHOST"] = b.Host ?? "localhost",
            ["PGPORT"] = b.Port.ToString(CultureInfo.InvariantCulture),
            ["PGDATABASE"] = b.Database ?? b.Username ?? "postgres",
            ["PGAPPNAME"] = applicationName,
            ["PGCONNECT_TIMEOUT"] = Math.Max(b.Timeout, 1).ToString(CultureInfo.InvariantCulture),
        };
        if (!string.IsNullOrEmpty(b.Username))
            environment["PGUSER"] = b.Username;
        if (!string.IsNullOrEmpty(b.Password))
            environment["PGPASSWORD"] = b.Password;
        if (!string.IsNullOrEmpty(b.Passfile))
            environment["PGPASSFILE"] = b.Passfile;
        environment["PGSSLMODE"] = b.SslMode switch
        {
            SslMode.Disable => "disable",
            SslMode.Allow => "allow",
            SslMode.Require => "require",
            SslMode.VerifyCA => "verify-ca",
            SslMode.VerifyFull => "verify-full",
            _ => "prefer",
        };
        return environment;
    }
}
