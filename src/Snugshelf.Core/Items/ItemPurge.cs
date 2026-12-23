using Snugshelf.Core.Metadata;
using Snugshelf.Core.Problems;

namespace Snugshelf.Core.Items;

/// <summary>Anlass einer harten Löschung (DATA_MODEL, D53).</summary>
public enum PurgeReason
{
    /// <summary><c>DELETE /items/{id}?purge=true</c>, Job <c>item-purge</c>. Nur hier dürfen Teilnehmer ablehnen.</summary>
    ItemPurge,

    /// <summary><c>DELETE /libraries/{id}</c>, Job <c>library-delete</c>, in Batches.</summary>
    LibraryDelete,

    /// <summary>Ordner aus einer Bibliothek entfernt. Keine Items, nur Zeilen, die am Ordner hängen (z. B. <c>TrashEntry</c>).</summary>
    FolderRemove,
}

/// <summary>
/// Ein Batch einer harten Löschung, wie ihn jeder <c>IItemPurgeParticipant</c> sieht (GAP-4, D61).
/// <list type="bullet">
/// <item><see cref="PurgeReason.ItemPurge"/>: ein Batch, <see cref="ItemIds"/> = Item samt allen Nachkommen, <see cref="IsFinal"/>.</item>
/// <item><see cref="PurgeReason.LibraryDelete"/>: Batches mit Item-IDs, Kinder vor Eltern. Der letzte Batch hat
/// <see cref="IsFinal"/> (Item-Liste ggf. leer), in seiner Transaktion löscht der Kern danach die Bibliothek selbst.
/// Zeilen an der Bibliothek oder ihren Ordnern (z. B. <c>TrashEntry</c>) räumen Teilnehmer in diesem letzten Batch ab.</item>
/// <item><see cref="PurgeReason.FolderRemove"/>: ein Batch ohne Items, mit <see cref="LibraryFolderId"/>, <see cref="IsFinal"/>.</item>
/// </list>
/// </summary>
public sealed record PurgeBatch(
    PurgeReason Reason,
    Guid LibraryId,
    IReadOnlyList<Guid> ItemIds,
    Guid? LibraryFolderId,
    bool IsFinal);

/// <summary>
/// Ablehnung durch einen Teilnehmer (nur <see cref="PurgeReason.ItemPurge"/> und die Route von <c>library-delete</c>), wird 409 mit
/// <see cref="Code"/> (404 for <c>item.not_found</c>); <see cref="Text"/> is the server text of the refusing site (D173).
/// </summary>
public sealed record PurgeRefusal(string Code, string Message, ProblemText? Text = null, IReadOnlyList<ProblemField>? Fields = null) : IProblemOutcome
{
    public int Status => Code == ItemErrors.NotFound ? 404 : 409;
}

/// <summary>Zähler eines Teilnehmers für das Sicherheits-Audit <c>ItemPurged</c>, Schlüssel <c>&lt;modul&gt;.&lt;zähler&gt;</c> (z. B. <c>import.parkedEvents</c>).</summary>
public sealed class PurgeCounters : Dictionary<string, long>
{
    public PurgeCounters()
        : base(StringComparer.Ordinal)
    {
    }

    public void Add(PurgeCounters other)
    {
        ArgumentNullException.ThrowIfNull(other);
        foreach (var (key, value) in other)
            this[key] = TryGetValue(key, out var current) ? current + value : value;
    }
}

/// <summary>Ergebnis einer harten Löschung.</summary>
public sealed record PurgeResult(PurgeRefusal? Refusal, PurgeCounters Counters)
{
    public bool Succeeded => Refusal is null;
}

/// <summary>
/// Harte Löschung (D53, Implementierung in <c>Data</c>, M1 Welle 1). Holt vor der Transaktion bzw. dem ersten Batch die
/// Locks in Katalog-Reihenfolge: <c>scan:{lib}</c>, <c>cleanup-run</c>, <c>import-source:{id}</c> aller Quellen mit
/// Quell-Items an den Items oder <c>ImportSourceLibrary</c> auf der Bibliothek, bei <c>library-delete</c> zusätzlich
/// <c>trash</c>, gehalten über alle Batches (D60). Ruft je Batch alle Teilnehmer in derselben Transaktion auf.
/// </summary>
public interface IItemPurger
{
    /// <summary>Synchrone Prüfung der Route <c>DELETE /items/{id}?purge=true</c>.</summary>
    Task<PurgeRefusal?> CheckItemAsync(Guid itemId, CancellationToken cancellationToken);

    /// <summary>Synchrone Prüfung der Route <c>DELETE /libraries/{id}</c> (nur offene Sessions, 409 <c>item.in_use</c>).</summary>
    Task<PurgeRefusal?> CheckLibraryAsync(Guid libraryId, CancellationToken cancellationToken);

    /// <summary>Job <c>item-purge</c>. Prüft im Job erneut, schreibt <c>ItemPurged</c> in derselben Transaktion.</summary>
    Task<PurgeResult> PurgeItemAsync(Guid itemId, Guid actorId, CancellationToken cancellationToken);

    /// <summary>Job <c>library-delete</c>. <paramref name="progress"/> bekommt 0 bis 1.</summary>
    Task<PurgeResult> DeleteLibraryAsync(Guid libraryId, Action<double> progress, CancellationToken cancellationToken);
}
