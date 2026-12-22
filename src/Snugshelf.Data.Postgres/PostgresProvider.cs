using Microsoft.EntityFrameworkCore;
using Npgsql;
using Snugshelf.Core.Data;
using Snugshelf.Data.Backup;
using Snugshelf.Data.Maintenance;
using Snugshelf.Data.Postgres.Backup;
using Snugshelf.Data.Postgres.Maintenance;
using Snugshelf.Data.Postgres.Search;
using Snugshelf.Data.Search;

namespace Snugshelf.Data.Postgres;

/// <summary>Postgres, der Standard (DATABASE.md). Unterstützt sind die Majors aus <see cref="SupportedMajors"/> (D25).</summary>
/// <param name="connectionString">Npgsql-Connection-String.</param>
/// <param name="client"><c>pg_dump</c>/<c>pg_restore</c> je Major, Standard die Clients des Images (<see cref="LocalPostgresClient"/>).</param>
public sealed class PostgresProvider(string connectionString, IPostgresClient? client = null) : IDatabaseProvider
{
    /// <summary>D25: die zwei jüngsten Majors. Neuere werden abgewiesen (kein passendes <c>pg_dump</c> im Image).</summary>
    public static readonly IReadOnlyList<int> SupportedMajors = [18, 19];

    /// <summary>ICU, Stärke 2: Groß-/Kleinschreibung egal, Akzente zählen, nicht-deterministisch (Spike a).</summary>
    public const string CaseInsensitiveCollation = "snugshelf_ci";

    public const string TrigramExtension = "pg_trgm";

    /// <summary>Byte-Reihenfolge wie SQLite (<c>BINARY</c>), damit Sortierung und Keyset auf <c>SortKey</c> übereinstimmen.</summary>
    public const string OrdinalCollation = "C";

    /// <summary>Berechnete Spalte des Suchindex (Schatten-Eigenschaft, nur in Postgres).</summary>
    public const string SearchVectorColumn = "SearchVector";

    public DatabaseKind Kind => DatabaseKind.Postgres;

    public string ConnectionString { get; } = connectionString;

    public void ConfigureDbContext(DbContextOptionsBuilder options)
    {
        ArgumentNullException.ThrowIfNull(options);
        options.UseNpgsql(WithoutJit(ConnectionString), o => o.MigrationsAssembly(typeof(PostgresProvider).Assembly.GetName().Name));
    }

    /// <summary>
    /// <c>jit=off</c> für die Verbindungen des Kontexts: Korrelierte Unterabfragen (Sortierung <c>userRating</c>) schätzt der
    /// Planer über den JIT-Schwellen, die Kompilierung kostete dann 230 bis 290 ms je Abfrage bei ~100 ms Ausführung
    /// (Messung 2026-11-26). Steht vorn, damit ein <c>-c jit=…</c> des Betreibers in <c>Options</c> gewinnt.
    /// </summary>
    public static string WithoutJit(string connectionString)
    {
        var builder = new NpgsqlConnectionStringBuilder(connectionString);
        builder.Options = string.IsNullOrWhiteSpace(builder.Options) ? JitOff : $"{JitOff} {builder.Options}";
        return builder.ConnectionString;
    }

    private const string JitOff = "-c jit=off";

    public void ConfigureConventions(ModelConfigurationBuilder configuration)
    {
        // uuid und timestamptz sind nativ, die gemeinsame UTC-Konvention reicht.
    }

    public void CustomizeModel(ModelBuilder model)
    {
        ArgumentNullException.ThrowIfNull(model);
        model.HasPostgresExtension(TrigramExtension);
        model.HasCollation(CaseInsensitiveCollation, locale: "und-u-ks-level2", provider: "icu", deterministic: false);
        // Suche und Sortierung (M2 Welle 0a): Suchtext als tsvector (GIN) und Trigramme (GIN), SortKey ordinal wie SQLite.
        var item = model.Entity<Core.Entities.Item>();
        item.Property(i => i.SortKey).UseCollation(OrdinalCollation);
        item.Property<NpgsqlTypes.NpgsqlTsVector>(SearchVectorColumn)
            .HasComputedColumnSql("""to_tsvector('simple', "SearchText")""", stored: true);
        item.HasIndex(SearchVectorColumn).HasMethod("gin");
        item.HasIndex(i => i.SearchText).HasMethod("gin").HasOperators("gin_trgm_ops");
    }

    public async Task<DatabaseServerCheck> CheckServerAsync(CancellationToken cancellationToken)
    {
        var target = Describe(ConnectionString);
        await using var connection = new NpgsqlConnection(Unpooled(ConnectionString, "snugshelf-startup-check"));
        try
        {
            await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (Exception e) when (e is NpgsqlException or ArgumentException or InvalidOperationException)
        {
            return DatabaseServerCheck.Unreachable(target, $"Cannot connect to PostgreSQL at {target}: {e.Message}");
        }

        var errors = new List<string>();
        var description = $"PostgreSQL {connection.ServerVersion} at {target}";

        if (VersionError(connection.PostgreSqlVersion.Major, connection.ServerVersion) is { } versionError)
            errors.Add(versionError);

        // D59: Die PID aus dem Verbindungsaufbau (BackendKeyData) ist bei einem Pooler dessen eigener Cancel-Key.
        await using var command = new NpgsqlCommand("SELECT pg_backend_pid()", connection);
        var backendPid = Convert.ToInt32(await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false), System.Globalization.CultureInfo.InvariantCulture);
        if (IsBehindPooler(connection.ProcessID, backendPid))
        {
            errors.Add($"A connection pooler (e.g. PgBouncer) sits between Snugshelf and PostgreSQL at {target}. Poolers are not supported "
                + "in any mode, because the start lock needs its own server session (D26, D59). Connect directly to PostgreSQL, "
                + "or use Database:Provider=sqlite.");
        }

        return new DatabaseServerCheck(true, description, errors, []);
    }

    /// <summary>D25: ältere und neuere Majors werden abgewiesen, die Meldung nennt die unterstützten.</summary>
    public static string? VersionError(int major, string serverVersion) =>
        SupportedMajors.Contains(major)
            ? null
            : $"PostgreSQL {serverVersion} is not supported. Supported major versions: {string.Join(", ", SupportedMajors)}. "
              + "Use one of them (major upgrade: DEPLOYMENT, 'snugshelf db backup' and 'db restore').";

    /// <summary>Spike d: verlässlich ist nur der Vergleich der beiden PIDs, abweichend in jedem PgBouncer-Modus.</summary>
    public static bool IsBehindPooler(int processIdFromStartup, int backendPid) => processIdFromStartup != backendPid;

    public async Task<IReadOnlyList<string>> PrepareSchemaAsync(CancellationToken cancellationToken)
    {
        await using var connection = new NpgsqlConnection(Unpooled(ConnectionString, "snugshelf-migration"));
        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);

        await using (var exists = new NpgsqlCommand("SELECT count(*) FROM pg_extension WHERE extname = @name", connection))
        {
            exists.Parameters.AddWithValue("name", TrigramExtension);
            if (Convert.ToInt64(await exists.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false), System.Globalization.CultureInfo.InvariantCulture) > 0)
                return [];
        }

        try
        {
            await using var create = new NpgsqlCommand($"CREATE EXTENSION IF NOT EXISTS {TrigramExtension}", connection);
            await create.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
            return [];
        }
        catch (PostgresException e)
        {
            return [$"The required extension {TrigramExtension} is missing and could not be created ({e.SqlState}: {e.MessageText}). "
                + $"Run as a superuser in database '{connection.Database}': CREATE EXTENSION {TrigramExtension};"];
        }
    }

    public IInstanceLock CreateInstanceLock() => new PostgresInstanceLock(Unpooled(ConnectionString, "snugshelf-instance-lock"));

    public IDatabaseBackup CreateBackup() => new PostgresBackup(this, client ?? new LocalPostgresClient());

    public IDatabaseMaintenance CreateMaintenance() => new PostgresMaintenance(this);

    public ISearchIndex CreateSearchIndex() => new PostgresSearchIndex();

    public bool IsForeignKeyViolation(Exception exception)
    {
        ArgumentNullException.ThrowIfNull(exception);
        for (Exception? current = exception; current is not null; current = current.InnerException)
        {
            if (current is PostgresException { SqlState: PostgresErrorCodes.ForeignKeyViolation })
                return true;
        }
        return false;
    }

    public async Task<DatabaseHealth> CheckHealthAsync(CancellationToken cancellationToken)
    {
        try
        {
            await using var connection = new NpgsqlConnection(ConnectionString);
            await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
            await using var command = new NpgsqlCommand("SELECT 1", connection);
            await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false);
            return new DatabaseHealth(true);
        }
        catch (NpgsqlException e)
        {
            return new DatabaseHealth(false, e.Message);
        }
    }

    /// <summary>Eigene, nicht gepoolte Verbindung (Start-Lock, Startprüfung): sonst landete sie im Npgsql-Pool.</summary>
    internal static string Unpooled(string connectionString, string applicationName) =>
        new NpgsqlConnectionStringBuilder(connectionString) { Pooling = false, ApplicationName = applicationName }.ConnectionString;

    /// <summary>Host, Port und Datenbank für Meldungen, nie das Passwort.</summary>
    public static string Describe(string connectionString)
    {
        try
        {
            var b = new NpgsqlConnectionStringBuilder(connectionString);
            return $"{b.Host}:{b.Port}/{b.Database ?? b.Username}";
        }
        catch (ArgumentException)
        {
            return "(invalid connection string)";
        }
    }
}
