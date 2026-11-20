namespace Snugshelf.Data.Lifecycle;

/// <summary>Angaben zu einem Lauf von <c>housekeeping</c>, die jeder Schritt sieht.</summary>
public sealed record HousekeepingContext(DateTimeOffset Now);

/// <summary>
/// Ergebnis eines Aufrufs. <see cref="Deleted"/> zählt die Zeilen (Log, <c>Job</c> hat kein Ergebnisfeld), <see cref="More"/> = es bleibt
/// noch etwas, der Host ruft den Schritt in einer neuen Transaktion erneut (Batches, damit keine Transaktion lange
/// sperrt). <see cref="AfterCommit"/> läuft nach dem Commit dieses Aufrufs.
/// </summary>
public sealed record HousekeepingStepResult(int Deleted, bool More = false, IAfterCommit? AfterCommit = null);

/// <summary>
/// Eine Aufbewahrungsfrist im Job <c>housekeeping</c> (D57, D63, DATA_MODEL „Aufbewahrung“). Der Host (Plan
/// <c>m1-nightly</c>) behält Reihenfolge, Transaktion je Aufruf und Audit, Fachmodule registrieren ihre Schritte per DI
/// (<c>services.AddSingleton&lt;IHousekeepingStep, …&gt;()</c>). Ein Schritt arbeitet nur im übergebenen Kontext, speichert
/// nicht selbst und gibt Seiteneffekte im Speicher erst über <see cref="HousekeepingStepResult.AfterCommit"/> frei.
/// Eine neue Tabelle mit Frist bringt ihren Schritt mit, ebenso die Anpassung bestehender Schritte, deren Bedingung von
/// ihr abhängt (z. B. <c>Device</c>, <c>MediaVersion</c>).
/// </summary>
public interface IHousekeepingStep
{
    /// <summary>Eindeutig, kebab-case (z. B. <c>admin-notices</c>), Name der Zähler im Log.</summary>
    string Name { get; }

    /// <summary>Reihenfolge, kleinere zuerst. Lücken lassen (10, 20, …).</summary>
    int Order { get; }

    Task<HousekeepingStepResult> RunAsync(SnugshelfDbContext db, HousekeepingContext context, CancellationToken cancellationToken);
}
