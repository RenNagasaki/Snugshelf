namespace Snugshelf.Core.Data;

/// <summary>
/// Aufgaben nur einmal laufen lassen (DATABASE.md, D54): ein Lock je Schlüssel aus dem Lock-Katalog
/// <see cref="JobLockKeys"/>. Mehrere nur in globaler Reihenfolge, am einfachsten über <c>AcquireAllAsync</c>.
/// In-process, weil D26 nur eine Instanz zulässt, für beide Provider gleich.
/// </summary>
public interface IJobLock
{
    /// <summary>Holt den Lock sofort oder gibt <c>null</c> zurück, wenn er belegt ist (Antwort z. B. 409).</summary>
    Task<IAsyncDisposable?> TryAcquireAsync(string key, CancellationToken cancellationToken);

    /// <summary>Wartet, bis der Lock frei ist.</summary>
    Task<IAsyncDisposable> AcquireAsync(string key, CancellationToken cancellationToken);
}
