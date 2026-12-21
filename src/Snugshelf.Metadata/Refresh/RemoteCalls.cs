using Snugshelf.Addons.Abstractions.Providers;
using Snugshelf.Metadata.Providers;
using Snugshelf.Metadata.Providers.Tmdb;

namespace Snugshelf.Metadata.Refresh;

/// <summary>
/// Zwischenspeicher der Netzabrufe (TMDB, Bilder samt Ablage im Cache) des Refreshs eines Items der obersten Ebene
/// (R-H1, B1-b): Der Job ruft den Refresh zuerst als Vorlauf ohne Transaktion auf, der die Abrufe ausführt und hier
/// ablegt, dann in der Schreibtransaktion, die sie nur noch von hier liest. So hält SQLite keine Schreibsperre über
/// Netzaufrufe. Abgelegt werden auch Ausfälle (<see cref="TmdbUnavailableException"/>), damit beide Durchläufe gleich
/// entscheiden, und Kopien veränderlicher Ergebnisse. Fehlt ein Abruf in der Transaktion (Zusammenführen: Ziel neu
/// refresht, oder ein <c>PATCH</c> zwischen den Durchläufen), wirft <see cref="RemoteCallMissedException"/>: Der Job rollt
/// zurück, holt im Vorlauf nach und wiederholt; danach erlaubt er Abrufe in der Transaktion (<see cref="AllowLive"/>).
/// </summary>
public sealed class RemoteCalls
{
    private readonly Dictionary<string, object?> _results = new(StringComparer.Ordinal);

    /// <summary>Rückfall: fehlende Abrufe in der Transaktion ausführen statt <see cref="RemoteCallMissedException"/>.</summary>
    public bool AllowLive { get; set; }

    /// <summary>Das Item der obersten Ebene, dessen Refresh gerade läuft (für den Nachhol-Vorlauf).</summary>
    internal Guid Top { get; set; }

    internal async Task<T> GetAsync<T>(string key, bool live, Func<Task<T>> fetch, Func<T, T>? copy = null)
    {
        if (!_results.TryGetValue(key, out var stored))
        {
            if (!live && !AllowLive)
                throw new RemoteCallMissedException(Top, key);
            try
            {
                stored = await fetch().ConfigureAwait(false);
            }
            catch (TmdbUnavailableException e)
            {
                stored = e;
            }
            catch (ProviderUnavailableException e)
            {
                stored = e;
            }
            _results[key] = stored;
        }
        if (stored is TmdbUnavailableException failed)
            throw new TmdbUnavailableException(failed.Message, failed);
        if (stored is ProviderUnavailableException unavailable)
            throw new ProviderUnavailableException(unavailable.Message, unavailable);
        var value = (T)stored!;
        return copy is null || value is null ? value : copy(value);
    }

    /// <summary>
    /// A provider call (D169 (14)): like <see cref="GetAsync{T}"/>, but the live fallback never calls the provider; a
    /// result missing then is that provider's failure for the item.
    /// </summary>
    internal Task<T> GetProviderAsync<T>(string key, bool live, Func<Task<T>> fetch)
    {
        if (!live && AllowLive && !_results.ContainsKey(key))
            throw new ProviderUnavailableException("The provider call was not prefetched.");
        return GetAsync(key, live, fetch);
    }

    internal static string CacheKey(params object?[] parts) => string.Join('\u001f', parts);
}

/// <summary>Ein Netzabruf fehlt im Zwischenspeicher (<see cref="RemoteCalls"/>), der Job holt ihn für <see cref="TopItemId"/> nach.</summary>
public sealed class RemoteCallMissedException(Guid topItemId, string key)
    : Exception($"Remote call {key} was not prefetched for item {topItemId}.")
{
    public Guid TopItemId => topItemId;
}
