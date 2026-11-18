namespace Snugshelf.Core.Data;

/// <summary>
/// Start-Lock (D26): genau eine Server-Instanz je Datenbank. Postgres hält einen Session-Advisory-Lock auf einer eigenen,
/// nicht gepoolten Verbindung, SQLite eine exklusiv gelockte Datei neben der DB (DATABASE.md „Start-Lock“).
/// Auch die CLI-Befehle für den gestoppten Server holen ihn (D41).
/// </summary>
public interface IInstanceLock : IAsyncDisposable, IDisposable
{
    /// <summary>Holt den Lock. <c>false</c>, wenn ihn eine andere Instanz hält.</summary>
    Task<bool> TryAcquireAsync(CancellationToken cancellationToken);

    /// <summary>
    /// Prüfung alle 30 s: Ist die Lock-Verbindung weg (z. B. Postgres-Neustart), holt der Lock sie sofort neu.
    /// <see cref="InstanceLockState.Lost"/> heißt: neu holen gescheitert, der Server fährt herunter.
    /// </summary>
    Task<InstanceLockState> CheckAsync(CancellationToken cancellationToken);
}

public enum InstanceLockState
{
    Held,
    Reacquired,
    Lost,
}
