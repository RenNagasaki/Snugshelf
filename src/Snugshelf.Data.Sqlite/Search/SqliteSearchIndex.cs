using Microsoft.EntityFrameworkCore;
using Snugshelf.Data.Search;

namespace Snugshelf.Data.Sqlite.Search;

/// <summary>
/// Suchindex über die FTS5-Tabelle <c>ItemSearch(SearchText)</c> ohne <c>content=</c> (rowids eines GUID-Schlüssels sind
/// nach <c>VACUUM</c>/<c>VACUUM INTO</c> nicht stabil). Die rowid zeigt auf <c>ItemSearchKey(Rowid INTEGER PRIMARY KEY,
/// ItemId)</c>, damit Trigger und Abfrage über den Schlüssel statt über eine volle Suche gehen. Gepflegt per Trigger auf
/// <c>Item</c> (Migration <c>AddPlayHistory</c>). Präfix je Wort, Rang aus <c>bm25</c>. Ohne Tippfehler-Rückfall (Grenze).
/// </summary>
public sealed class SqliteSearchIndex : ISearchIndex
{
    /// <summary>Name der FTS5-Tabelle, auch in der Migration.</summary>
    public const string Table = "ItemSearch";

    public IQueryable<SearchHit> Match(SnugshelfDbContext db, string query)
    {
        ArgumentNullException.ThrowIfNull(db);
        var terms = SearchTerms.Split(query);
        if (terms.Count == 0)
            return db.Database.SqlQuery<SearchHit>($"SELECT ItemId, 0.0 AS Rank FROM ItemSearchKey WHERE 0");
        // Jedes Wort als FTS5-String mit Präfix ("abc"*): Operatoren und Spaltenfilter werden nie gedeutet.
        var match = string.Join(' ', terms.Select(t => $"\"{t}\"*"));
        return db.Database.SqlQuery<SearchHit>(
            $"SELECT k.ItemId AS ItemId, -bm25(ItemSearch) AS Rank FROM ItemSearch JOIN ItemSearchKey k ON k.Rowid = ItemSearch.rowid WHERE ItemSearch MATCH {match}");
    }
}
