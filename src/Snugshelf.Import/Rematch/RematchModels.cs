using System.Text.Json;
using System.Text.Json.Nodes;
using Snugshelf.Core.Import;

namespace Snugshelf.Import.Rematch;

/// <summary>Schlüssel in <c>Job.Result</c> und <c>import-progress</c> des Neuabgleichs (D98, Texte <c>jobs.result.*</c>).</summary>
public static class RematchResults
{
    /// <summary>Geprüfte Quell-Items.</summary>
    public const string Candidates = "import.candidates";

    /// <summary>Quell-Items mit einem anderen (neuen) Item.</summary>
    public const string Rematched = "import.rematched";

    /// <summary>Quell-Items, die wieder dasselbe Item treffen.</summary>
    public const string SameItem = "import.same-item";

    /// <summary>Ohne Treffer (wie im Lauf).</summary>
    public const string Unmatched = "import.unmatched";

    public const string Conflicts = "import.conflicts";

    /// <summary>Records, deren Zustand am Item zusammengeführt wurde (wie im Lauf).</summary>
    public const string Imported = "import.imported";

    public const string AssignmentsApplied = "import.assignments-applied";

    public const string AssignmentsSkipped = "import.assignments-skipped";

    /// <summary>Übersprungene Zuordnungen je Grund (der Job speichert nur einen Code als Fehler, IMPORT „Viele Bestätigungen“).</summary>
    public static string SkippedBecause(string code) => code switch
    {
        ImportErrors.ItemNotFound => "import.skipped-item-not-found",
        ImportErrors.KindMismatch => "import.skipped-kind-mismatch",
        _ => "import.skipped-item-not-eligible",
    };
}

/// <summary>Ein Quell-Item im Neuabgleich, wie gespeichert.</summary>
internal sealed record StoredSourceItem(
    Guid Id,
    Guid ImportSourceId,
    string SourceItemKey,
    string SourceLibraryKey,
    Core.Entities.ItemKind Kind,
    Guid? ItemId,
    Core.Entities.ImportMatchStatus Status,
    Core.Entities.ImportMatchedBy MatchedBy,
    string SourceExternalIds,
    string? SourcePath)
{
    /// <summary>Einzige Abbildung aus der Tabelle (übersetzbar für EF).</summary>
    public static System.Linq.Expressions.Expression<Func<Core.Entities.ImportSourceItem, StoredSourceItem>> Projection { get; } =
        s => new StoredSourceItem(s.Id, s.ImportSourceId, s.SourceItemKey, s.SourceLibraryKey, s.Kind, s.ItemId, s.Status, s.MatchedBy, s.SourceExternalIds, s.SourcePath);
}

internal static class RematchJson
{
    public static JsonObject? ParseObject(string? json)
    {
        if (string.IsNullOrWhiteSpace(json))
            return null;
        try
        {
            return JsonNode.Parse(json) as JsonObject;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    /// <summary>Zustand eines Records als <see cref="ImportedState"/> ohne Plays (Hash gleich dem gespeicherten).</summary>
    public static ImportedState? StateOf(string sourceItemKey, string sourceState)
    {
        ImportedSourceState? state;
        try
        {
            state = ImportedSourceState.FromJson(sourceState);
        }
        catch (JsonException)
        {
            return null;
        }
        return state is null ? null : new ImportedState(sourceItemKey, state.Watched, state.WatchedAt, state.PlayCount, state.LastPlayedAt, state.PositionTicks, state.Rating, []);
    }
}
