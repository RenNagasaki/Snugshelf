using Snugshelf.Core.Items;

namespace Snugshelf.Data.Items;

/// <summary>
/// Ein Paar zusammengeführter Items derselben Ebene (Film → Film, Serie → Serie, Staffel → Staffel, Episode → Episode,
/// D67). <see cref="FromItemId"/> ist das neue Item, das danach gelöscht wird, <see cref="IntoItemId"/> das bleibende.
/// </summary>
public sealed record ItemMergePair(Guid FromItemId, Guid IntoItemId);

/// <summary>
/// Ein Zusammenführen nach D67, wie es jeder <see cref="IItemMergeParticipant"/> sieht.
/// <list type="bullet">
/// <item><see cref="Pairs"/>: Wurzel zuerst, dann Staffeln, dann Episoden. Jedes <see cref="ItemMergePair.FromItemId"/>
/// wird nach allen Teilnehmern gelöscht (Blätter zuerst), ohne <c>IItemPurger</c> und ohne Audit <c>ItemPurged</c>.</item>
/// <item><see cref="Reparented"/>: Kinder eines Quell-Items ohne Gegenstück am Ziel. Sie behalten ihre ID und hängen
/// danach unter dem Ziel (Episode unter der passenden Ziel-Staffel, sonst die Staffel unter der Ziel-Serie). Ihre Zeilen
/// bleiben, wo sie sind, Teilnehmer müssen für sie nichts tun.</item>
/// </list>
/// </summary>
public sealed record ItemMerge(
    Guid LibraryId,
    IReadOnlyList<ItemMergePair> Pairs,
    IReadOnlyList<Guid> Reparented);

/// <summary>
/// Teilnehmer eines Zusammenführens nach D67, je Fachmodul einer, das Zeilen am Item hält (ab M2 <c>UserItemState</c>,
/// <c>PlayEvent</c>, ab M3 <c>Streaming</c>, ab M3.5 <c>Import</c>, ab M4 <c>Cleanup</c>). Gegenstück zu
/// <see cref="IItemPurgeParticipant"/>: Wer eine Tabelle mit Item-FK anlegt, bringt beide mit (ROADMAP „Paralleles
/// Arbeiten“, Welle 0). Fehlt der Teilnehmer, löscht das Zusammenführen die Zeilen des neuen Items mit oder scheitert am
/// FK (<c>RESTRICT</c>). In M1 gibt es keinen, <c>IEnumerable&lt;IItemMergeParticipant&gt;</c> ist leer.
/// <para>Ablauf beim Aufrufer (<c>MetadataRefresher</c>, im Job <c>metadata-refresh</c> unter <c>scan:{lib}</c>):
/// <see cref="LockKeysAsync"/> aller Teilnehmer, die Schlüssel per <c>AcquireAllAsync</c> holen (nur Ränge über
/// <c>scan:{lib}</c>, z. B. <c>cleanup-run</c> ab M4, <c>import-source:{id}</c> ab M3.5), und zwar vor <c>BeginTransaction</c>
/// (D67 Punkt 6): Fehlen sie, rollt der Job das Item zurück, holt sie und wiederholt es. Dann <see cref="CheckAsync"/> aller,
/// bei einer Ablehnung kein Zusammenführen. Danach verschiebt der Kern Versionen und Kinder (im Kontext, noch nicht
/// gespeichert), dann <see cref="ApplyAsync"/> aller, dann speichert der Aufrufer und löscht die Quell-Items (D67 Punkt 4).
/// Teilnehmer speichern nicht selbst, im selben Kontext und in derselben Transaktion.</para>
/// </summary>
public interface IItemMergeParticipant
{
    /// <summary>Präfix der Zähler (<c>streaming</c>, <c>import</c>, <c>cleanup</c> …).</summary>
    string Module { get; }

    /// <summary>
    /// Lock-Schlüssel aus <c>JobLockKeys</c>, die das Zusammenführen für die eigenen Zeilen braucht (z. B. die
    /// <c>import-source:{id}</c> der Quellen mit Quell-Items an einem der Items). Nur lesen. Leer, wenn keine nötig sind.
    /// </summary>
    Task<IReadOnlyList<string>> LockKeysAsync(SnugshelfDbContext db, ItemMerge merge, CancellationToken cancellationToken);

    /// <summary>
    /// Lehnt ab, wenn das Zusammenführen jetzt nicht sein darf (Kandidat in <c>EXECUTING</c> ab M4; offene Sessions hängt <c>streaming</c> um, D80).
    /// Der Aufrufer führt dann nicht zusammen und meldet einen Hinweis mit <see cref="PurgeRefusal.Code"/>.
    /// </summary>
    Task<PurgeRefusal?> CheckAsync(SnugshelfDbContext db, ItemMerge merge, CancellationToken cancellationToken);

    /// <summary>
    /// Führt die eigenen Zeilen jedes Paars zusammen, statt sie nur umzuhängen: Treffen Zeilen beider Items auf einen
    /// Unique-Schlüssel (z. B. <c>UserItemState</c> je User und Item, ein Admin-Schutz je Item), gewinnt die Zeile am Ziel,
    /// Zeitstempel nehmen das Maximum, Caches wie <c>PlayCount</c> baut der Teilnehmer aus den Events neu auf (D31).
    /// Events wandern ans Ziel, keine Historie geht verloren. Meldet Zähler für <c>Job.Result</c>.
    /// </summary>
    Task<PurgeCounters> ApplyAsync(SnugshelfDbContext db, ItemMerge merge, CancellationToken cancellationToken);
}
