using Snugshelf.Core.Import;

namespace Snugshelf.Import.Sources;

/// <summary>
/// Die registrierten Quellen nach <c>SourceType</c> (Review M3.5 H-9): einzige Stelle, an der Quellen-Dienst, Lauf und
/// <c>IHistorySync</c> den Handler zu <c>ImportSource.Type</c> finden. Unbekannter Typ → der Aufrufer meldet 400
/// <c>import.source_type_unknown</c> (Anlegen) bzw. lässt den Lauf mit diesem Code scheitern. Zwei Handler mit demselben
/// Typ sind ein Fehler der Registrierung: Der Konstruktor wirft, also schon beim ersten Auflösen. Die Quelle
/// <c>test</c> (<see cref="Testing.TestWatchHistorySource"/>) zählt nur mit <c>Import:TestSource=true</c> (D103).
/// </summary>
public sealed class WatchHistorySources
{
    private readonly Dictionary<string, IWatchHistorySource> _byType;

    public WatchHistorySources(IEnumerable<IWatchHistorySource> sources)
        : this(sources, testSource: false)
    {
    }

    [Microsoft.Extensions.DependencyInjection.ActivatorUtilitiesConstructor]
    public WatchHistorySources(IEnumerable<IWatchHistorySource> sources, Snugshelf.Core.Configuration.SnugshelfSettings settings)
        : this(sources, settings?.Import.TestSource == true)
    {
    }

    private WatchHistorySources(IEnumerable<IWatchHistorySource> sources, bool testSource)
    {
        ArgumentNullException.ThrowIfNull(sources);
        _byType = new Dictionary<string, IWatchHistorySource>(StringComparer.Ordinal);
        foreach (var source in sources)
        {
            if (source is Testing.TestWatchHistorySource && !testSource)
                continue;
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
