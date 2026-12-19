namespace Snugshelf.Data.Lifecycle;

/// <summary>Angaben aus der Restore-Marke <c>Ready</c> (D52), die jeder Schritt sieht.</summary>
public sealed record RestoreFollowUpContext(DateTimeOffset ArchivedAt, bool KeepLogins, DateTimeOffset Now);

/// <summary>
/// Ergebnis eines Schritts. <see cref="Affected"/> landet unter <see cref="IRestoreFollowUpStep.Name"/> im Audit
/// <c>DatabaseRestored</c>, <see cref="AfterCommit"/> läuft nach dem Commit des Nachlaufs.
/// </summary>
public sealed record RestoreFollowUpStepResult(int Affected, IAfterCommit? AfterCommit = null);

/// <summary>
/// Ein fachlicher Teil des Nachlaufs nach einem Restore (Startschritt 9, D52, D63): Sessions schließen (M3), Löschläufe
/// anhalten (M4). <c>RestoreFollowUp</c> im Host behält Reihenfolge, Transaktion, Audit und Marke, ruft die Schritte nach
/// den eigenen Teilen (Anmeldungen, Jobs) im selben Kontext und vor dem Löschen der Marke. Ein Schritt speichert nicht
/// selbst. Registrierung per DI (<c>services.AddSingleton&lt;IRestoreFollowUpStep, …&gt;()</c>).
/// </summary>
public interface IRestoreFollowUpStep
{
    /// <summary>Eindeutig, camelCase (z. B. <c>closedSessions</c>), Schlüssel im Audit.</summary>
    string Name { get; }

    /// <summary>Reihenfolge, kleinere zuerst. Lücken lassen (10, 20, …).</summary>
    int Order { get; }

    Task<RestoreFollowUpStepResult> RunAsync(SnugshelfDbContext db, RestoreFollowUpContext context, CancellationToken cancellationToken);
}
