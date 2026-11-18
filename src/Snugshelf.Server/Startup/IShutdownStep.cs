namespace Snugshelf.Server.Startup;

/// <summary>
/// Ein Schritt des Graceful Shutdown (ARCHITECTURE §9), in aufsteigender <see cref="Order"/>:
/// 1) Readiness rot (der Koordinator selbst), 2) Fortschrittspuffer schreiben (M3), 3) FFmpeg beenden und
/// <c>/transcode</c> leeren (M3), 4) Aufgaben abbrechen (M1). Fachmodule registrieren ihre Schritte per DI.
/// </summary>
public interface IShutdownStep
{
    /// <summary>Reihenfolge laut §9: 20 Fortschritt, 30 FFmpeg, 40 Aufgaben.</summary>
    int Order { get; }

    string Name { get; }

    Task RunAsync(CancellationToken cancellationToken);
}
