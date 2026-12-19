namespace Snugshelf.Data.Lifecycle;

/// <summary>Reihenfolge der Shutdown-Schritte laut ARCHITECTURE §9 (Schritt 1, Readiness rot, ist der Koordinator selbst).</summary>
public static class ShutdownOrder
{
    /// <summary>2) Fortschritts- und Aktivitätspuffer schreiben.</summary>
    public const int Progress = 20;

    /// <summary>3) FFmpeg beenden und <c>/transcode</c> leeren (M3, <c>m3-transcode</c>).</summary>
    public const int Transcode = 30;

    /// <summary>4) Aufgaben abbrechen (M1).</summary>
    public const int Jobs = 40;
}

/// <summary>
/// Ein Schritt des Graceful Shutdown (ARCHITECTURE §9), in aufsteigender <see cref="Order"/> (<see cref="ShutdownOrder"/>).
/// Liegt in Data (Welle 0b M3, B-2), damit Fachmodule ihre Schritte per DI registrieren, ohne den Host zu kennen;
/// der Koordinator ist <c>Server/Startup/ShutdownCoordinator</c>.
/// </summary>
public interface IShutdownStep
{
    /// <summary>Einer der Werte aus <see cref="ShutdownOrder"/>.</summary>
    int Order { get; }

    string Name { get; }

    Task RunAsync(CancellationToken cancellationToken);
}
