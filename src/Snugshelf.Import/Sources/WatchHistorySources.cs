using Snugshelf.Core.Import;

namespace Snugshelf.Import.Sources;

/// <summary>
/// Die registrierten Quellen nach <c>SourceType</c> (Review M3.5 H-9): einzige Stelle, an der Quellen-Dienst, Lauf und
/// <c>IHistorySync</c> den Handler zu <c>ImportSource.Type</c> finden. Unbekannter Typ → der Aufrufer meldet 400
/// <c>import.source_type_unknown</c> (Anlegen) bzw. lässt den Lauf mit diesem Code scheitern. Zwei Handler mit demselben
/// Typ sind ein Fehler der Registrierung: Der Konstruktor wirft, also schon beim ersten Auflösen.
/// </summary>
public sealed class WatchHistorySources
{
    private readonly Dictionary<string, IWatchHistorySource> _byType;

    public WatchHistorySources(IEnumerable<IWatchHistorySource> sources)
    {
        ArgumentNullException.ThrowIfNull(sources);
        _byType = new Dictionary<string, IWatchHistorySource>(StringComparer.Ordinal);
        foreach (var source in sources)
        {
            if (!_byType.TryAdd(source.SourceType, source))
                throw new InvalidOperationException($"Two import sources are registered for type '{source.SourceType}'.");
        }
    }

    /// <summary>Alle Typen, sortiert (z. B. für die Auswahl beim Anlegen).</summary>
    public IReadOnlyList<string> Types => [.. _byType.Keys.Order(StringComparer.Ordinal)];

    public bool TryGet(string type, [System.Diagnostics.CodeAnalysis.NotNullWhen(true)] out IWatchHistorySource? source)
    {
        ArgumentNullException.ThrowIfNull(type);
        return _byType.TryGetValue(type, out source);
    }
}
