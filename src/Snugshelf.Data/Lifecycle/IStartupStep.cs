namespace Snugshelf.Data.Lifecycle;

/// <summary>Reservierte Plätze in der Startreihenfolge (ARCHITECTURE §9), die Fachmodule über <see cref="IStartupStep"/> füllen.</summary>
public static class StartupSlots
{
    /// <summary>11) offene Sessions laden bzw. schließen (M3, D32).</summary>
    public const int Sessions = 11;

    /// <summary>12) Kandidaten in <c>EXECUTING</c> als <c>cleanup-run</c> fortsetzen (M4, GAP-6).</summary>
    public const int CleanupRuns = 12;

    public static IReadOnlyList<int> All { get; } = [Sessions, CleanupRuns];
}

/// <summary>
/// Ein Startschritt eines Fachmoduls auf einem reservierten Platz (D63). <c>StartupSequence</c> im Host ruft die Schritte
/// nach Schritt 10 (Jobs auf <c>Interrupted</c>) und vor 13 (Setup) auf, nach <see cref="Slot"/>, im selben Platz nach
/// <see cref="Name"/>. Abhängigkeiten (DB-Kontexte, Register, Scheduler) kommen per Konstruktor. Ein Fehler wirft und
/// bricht den Start ab. Ein unbekannter Platz bricht den Start ebenfalls ab. Registrierung per DI
/// (<c>services.AddSingleton&lt;IStartupStep, …&gt;()</c>).
/// </summary>
public interface IStartupStep
{
    /// <summary>Einer der Werte aus <see cref="StartupSlots"/>.</summary>
    int Slot { get; }

    /// <summary>Für Log und Reihenfolge im Platz.</summary>
    string Name { get; }

    Task RunAsync(CancellationToken cancellationToken);
}
