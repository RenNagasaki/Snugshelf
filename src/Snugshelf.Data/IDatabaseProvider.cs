using Microsoft.EntityFrameworkCore;
using Snugshelf.Core.Data;

namespace Snugshelf.Data;

/// <summary>
/// Kapselt nur, was sich zwischen Postgres und SQLite wirklich unterscheidet (DATABASE.md „Schichtung“). EF Core ist
/// die Abstraktion für Abfragen. Gewählt wird genau einmal beim Start (Host, <c>Database:Provider</c>).
/// Fähigkeiten mit eigener Implementierung je Datenbank liefert der Provider über Fabrikmethoden (z. B.
/// <see cref="CreateInstanceLock"/>), weil die Einstellungen erst nach dem Aufbau der DI feststehen.
/// </summary>
public interface IDatabaseProvider
{
    DatabaseKind Kind { get; }

    /// <summary><c>UseNpgsql</c> bzw. <c>UseSqlite</c> samt Migrations-Assembly.</summary>
    void ConfigureDbContext(DbContextOptionsBuilder options);

    /// <summary>Typ-Konventionen nach den gemeinsamen (z. B. <see cref="DateTimeOffset"/> als Ticks bei SQLite).</summary>
    void ConfigureConventions(ModelConfigurationBuilder configuration);

    /// <summary>Collations, Indexe, Spaltentypen, Extensions.</summary>
    void CustomizeModel(ModelBuilder model);

    /// <summary>
    /// Startschritt 4: Server bzw. Datei erreichbar und unterstützt? Postgres: Major-Version (D25), kein Pooler (D59).
    /// SQLite: Warnung auf Netz- oder FUSE-Dateisystem.
    /// </summary>
    Task<DatabaseServerCheck> CheckServerAsync(CancellationToken cancellationToken);

    /// <summary>Startschritt 8 vor der Migration: Voraussetzungen anlegen (Postgres: <c>pg_trgm</c>). Liefert Fehler.</summary>
    Task<IReadOnlyList<string>> PrepareSchemaAsync(CancellationToken cancellationToken);

    /// <summary>Start-Lock (D26) für diese Datenbank. Jeder Aufruf liefert einen neuen, noch nicht gehaltenen Lock.</summary>
    IInstanceLock CreateInstanceLock();

    /// <summary>Backup und Restore dieser DB samt Restore-Marke (M1, DATABASE.md „Backup und Restore“).</summary>
    Backup.IDatabaseBackup CreateBackup();

    /// <summary>Pflege dieser DB für den Job <c>db-maintenance</c> (D66 Punkt 8, DATABASE.md „Fähigkeiten“).</summary>
    Maintenance.IDatabaseMaintenance CreateMaintenance();

    /// <summary>Suchindex dieser DB (M2, <see cref="Search.ISearchIndex"/>), nur lesend.</summary>
    Search.ISearchIndex CreateSearchIndex();

    /// <summary>Für <c>/health/ready</c>: Verbindung möglich?</summary>
    Task<DatabaseHealth> CheckHealthAsync(CancellationToken cancellationToken);

    /// <summary>
    /// True when <paramref name="exception"/> or one of its inner exceptions is this database's foreign key violation
    /// (D172, e.g. the retry of <c>feed-retention</c>).
    /// </summary>
    bool IsForeignKeyViolation(Exception exception);
}

/// <summary>Ergebnis von Startschritt 4. <see cref="Reachable"/> = false heißt: keine Verbindung (andere Exit-Code-Klasse).</summary>
public sealed record DatabaseServerCheck(bool Reachable, string Description, IReadOnlyList<string> Errors, IReadOnlyList<string> Warnings)
{
    public bool IsOk => Reachable && Errors.Count == 0;

    public static DatabaseServerCheck Unreachable(string description, string error) => new(false, description, [error], []);
}

public sealed record DatabaseHealth(bool Healthy, string? Problem = null);
