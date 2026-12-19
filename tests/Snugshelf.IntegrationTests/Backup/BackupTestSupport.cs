using System.Buffers.Binary;
using System.Diagnostics;
using System.Globalization;
using System.Text.Json.Nodes;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Snugshelf.Core.Data;
using Snugshelf.Data;
using Snugshelf.Data.Postgres;
using Snugshelf.Data.Postgres.Backup;
using Snugshelf.Data.Sqlite;
using Snugshelf.IntegrationTests.Database;
using Snugshelf.Server.Backup;
using Snugshelf.Server.Cli;
using Snugshelf.Server.Startup;

namespace Snugshelf.IntegrationTests.Backup;

/// <summary>
/// <c>pg_dump</c>/<c>pg_restore</c> für Tests: die Clients des Images bzw. der CI (<c>/usr/lib/postgresql/&lt;major&gt;/bin</c>,
/// <c>tools/install-postgresql-client.sh</c>), sonst (z. B. macOS) dasselbe Werkzeug im Container <c>postgres:&lt;major&gt;</c> mit
/// Host-Netz. Der Server wählt den Client weiterhin nach seiner Major-Version.
/// </summary>
public static class TestPostgresClient
{
    public static IPostgresClient Instance { get; } = Directory.Exists(LocalPostgresClient.DefaultRoot)
        ? new LocalPostgresClient()
        : new DockerPostgresClient();

    private sealed class DockerPostgresClient : IPostgresClient
    {
        public Task<PostgresToolResult> RunAsync(PostgresToolCall call, CancellationToken cancellationToken)
        {
            var start = new ProcessStartInfo("docker")
            {
                RedirectStandardInput = call.Input is not null,
                RedirectStandardOutput = call.Output is not null,
                RedirectStandardError = true,
                UseShellExecute = false,
            };
            start.ArgumentList.Add("run");
            start.ArgumentList.Add("--rm");
            if (call.Input is not null)
                start.ArgumentList.Add("-i");
            start.ArgumentList.Add("--network");
            start.ArgumentList.Add("host");
            foreach (var (key, value) in call.Environment)
            {
                // Nur der Name in der Kommandozeile, der Wert kommt aus der Umgebung des docker-Prozesses.
                start.ArgumentList.Add("-e");
                start.ArgumentList.Add(key);
                start.Environment[key] = value;
            }
            start.ArgumentList.Add(call.ServerMajor == 19 ? "postgres:19rc2" : $"postgres:{call.ServerMajor.ToString(CultureInfo.InvariantCulture)}");
            start.ArgumentList.Add(call.Tool);
            foreach (var argument in call.Arguments)
                start.ArgumentList.Add(argument);
            return ProcessRunner.RunAsync(start, call.Input, call.Output, cancellationToken);
        }
    }
}

/// <summary>Provider, CLI-Aufrufe und Host-Start der Backup-Tests, immer mit <see cref="TestPostgresClient"/>.</summary>
public static class BackupTestSupport
{
    public static CancellationToken Ct => TestContext.Current.CancellationToken;

    public static IDatabaseProvider Provider(TestDatabase db) => db.Kind == DatabaseKind.Postgres
        ? new PostgresProvider(db.ConnectionString!, TestPostgresClient.Instance)
        : new SqliteProvider(db.SqlitePath);

    public static string ConfigDirectory(TestDatabase db) => Path.Combine(db.Root, "config");

    public static string BackupDirectory(TestDatabase db) => Path.Combine(ConfigDirectory(db), "backups");

    public static string KeysDirectory(TestDatabase db) => Path.Combine(ConfigDirectory(db), "keys");

    public static (string, string?)[] AdminSetup { get; } = [("Setup:AdminUser", "root"), ("Setup:AdminPassword", "correct horse")];

    public static async Task<TestHost> StartAsync(TestDatabase db, params (string Key, string? Value)[] extra) =>
        await TestHost.StartAsync(db.Root, db.Settings(extra), Ct, s => s.AddSingleton<IDatabaseProvider>(Provider(db)));

    /// <summary>Wie <see cref="StartOkAsync"/>, mit eigenen Diensten (z. B. Schritte der Erweiterungspunkte, D63).</summary>
    public static async Task<TestHost> StartOkWithAsync(TestDatabase db, Action<IServiceCollection> configure)
    {
        var host = await TestHost.StartAsync(db.Root, db.Settings(), Ct, s =>
        {
            s.AddSingleton<IDatabaseProvider>(Provider(db));
            configure(s);
        });
        Assert.True(host.ExitCode == ExitCodes.Ok, host.Messages);
        return host;
    }

    public static async Task<TestHost> StartOkAsync(TestDatabase db, params (string Key, string? Value)[] extra)
    {
        var host = await StartAsync(db, extra);
        Assert.True(host.ExitCode == ExitCodes.Ok, host.Messages);
        return host;
    }

    public static async Task<(int Code, string Output, string Error)> DbAsync(TestDatabase db, (string Key, string? Value)[] extra, params string[] args)
    {
        using var output = new StringWriter();
        using var error = new StringWriter();
        var code = await DbCommand.RunAsync(args, Configuration(db, extra), output, error, Ct, _ => Provider(db), () => null);
        return (code, output.ToString(), error.ToString());
    }

    public static Task<(int Code, string Output, string Error)> DbAsync(TestDatabase db, params string[] args) => DbAsync(db, [], args);

    /// <summary><c>db backup</c>, erwartet Erfolg, gibt den Pfad des Archivs.</summary>
    public static async Task<string> BackupAsync(TestDatabase db, params (string Key, string? Value)[] extra)
    {
        var (code, output, error) = await DbAsync(db, extra, "backup");
        Assert.True(code == ExitCodes.Ok, error);
        const string prefix = "Backup written to ";
        var line = output.Split('\n').Single(l => l.StartsWith(prefix, StringComparison.Ordinal));
        return line[prefix.Length..].Trim();
    }

    public static async Task<string> RestoreOkAsync(TestDatabase db, string archive, params string[] options)
    {
        var (code, output, error) = await DbAsync(db, ["restore", archive, .. options]);
        Assert.True(code == ExitCodes.Ok, output + error);
        return output;
    }

    public static Task<Snugshelf.Data.Backup.RestoreMarker?> ReadMarkerAsync(TestDatabase db) => Provider(db).CreateBackup().ReadMarkerAsync(Ct);

    private static IConfiguration Configuration(TestDatabase db, (string Key, string? Value)[] extra)
    {
        var settings = db.Settings(
            [("Paths:Config", ConfigDirectory(db)),
            ("Paths:Cache", Path.Combine(db.Root, "cache")),
            ("Paths:Transcode", Path.Combine(db.Root, "transcode")),
            .. extra]);
        return new ConfigurationBuilder().AddInMemoryCollection(settings).Build();
    }

    /// <summary>Schreibt das Manifest eines Archivs um (ohne die Daten anzufassen), z. B. um ein manipuliertes Archiv zu bauen.</summary>
    public static async Task RewriteManifestAsync(string archive, Action<JsonObject> change)
    {
        var bytes = await File.ReadAllBytesAsync(archive, Ct);
        const int magicLength = 17;
        var length = BinaryPrimitives.ReadInt32BigEndian(bytes.AsSpan(magicLength, 4));
        var manifest = JsonNode.Parse(bytes.AsSpan(magicLength + 4, length))!.AsObject();
        change(manifest);
        var newManifest = System.Text.Encoding.UTF8.GetBytes(manifest.ToJsonString());
        using var stream = new MemoryStream();
        stream.Write(bytes.AsSpan(0, magicLength));
        var lengthBytes = new byte[4];
        BinaryPrimitives.WriteInt32BigEndian(lengthBytes, newManifest.Length);
        stream.Write(lengthBytes);
        stream.Write(newManifest);
        stream.Write(bytes.AsSpan(magicLength + 4 + length));
        await File.WriteAllBytesAsync(archive, stream.ToArray(), Ct);
    }
}
