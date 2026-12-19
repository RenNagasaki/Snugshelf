using Snugshelf.Core.Items;

namespace Snugshelf.Data.Items;

/// <summary>
/// Teilnehmer einer harten Löschung, je Fachmodul einer (D53, Signatur GAP-4/D61). Liegt in <c>Data</c> statt in
/// <c>Core</c>, weil er im Kontext und in der Transaktion des Purgers arbeitet (wie <c>IUserDeletionStep</c>). Der Kern
/// greift so in keine Tabelle eines Fachmoduls. Teilnehmer speichern nicht selbst, das tut der Purger nach allen.
/// </summary>
public interface IItemPurgeParticipant
{
    /// <summary>Präfix der Zähler (<c>import</c>, <c>streaming</c>, <c>cleanup</c>).</summary>
    string Module { get; }

    /// <summary>
    /// Lock-Schlüssel aus <c>JobLockKeys</c> über <c>scan:{lib}</c> und <c>cleanup-run</c> hinaus, die die Löschung in
    /// <paramref name="libraryId"/> für die eigenen Zeilen braucht (ab M3.5 <c>import-source:{id}</c> jeder Quelle mit
    /// Quell-Items in der Bibliothek oder einer Bibliotheks-Zuordnung auf sie). Eine Obermenge ist erlaubt. Nur lesen, der
    /// Purger holt alle vor der Transaktion bzw. dem ersten Batch und hält sie bis zum Ende.
    /// </summary>
    Task<IReadOnlyList<string>> LockKeysAsync(SnugshelfDbContext db, PurgeReason reason, Guid libraryId, CancellationToken cancellationToken);

    /// <summary>
    /// Darf nur bei <see cref="PurgeReason.ItemPurge"/> ablehnen (synchron in der Route und im Job erneut) und bei
    /// <see cref="PurgeReason.LibraryDelete"/> nur in der Route (Batch ohne Items = ganze Bibliothek, nur <c>item.in_use</c>).
    /// Im Job von <c>library-delete</c> fragt der Purger nicht.
    /// </summary>
    Task<PurgeRefusal?> CheckAsync(SnugshelfDbContext db, PurgeBatch batch, CancellationToken cancellationToken);

    /// <summary>Räumt die eigenen Zeilen des Batches ab und meldet Zähler für das Audit.</summary>
    Task<PurgeCounters> ApplyAsync(SnugshelfDbContext db, PurgeBatch batch, CancellationToken cancellationToken);
}
