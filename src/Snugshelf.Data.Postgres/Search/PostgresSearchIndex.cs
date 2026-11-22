using Microsoft.EntityFrameworkCore;
using Snugshelf.Data.Search;

namespace Snugshelf.Data.Postgres.Search;

/// <summary>
/// Suchindex über die berechnete Spalte <c>Item."SearchVector"</c> (<c>to_tsvector('simple', "SearchText")</c>, GIN) und
/// den <c>pg_trgm</c>-GIN auf <c>"SearchText"</c> (Plan <c>m2-search</c>).
/// <list type="bullet">
/// <item>Volltext: Präfix je Wort (<c>'wort':*</c>), alle Wörter müssen vorkommen, Rang aus <c>ts_rank</c>.</item>
/// <item>Tippfehler: ab <see cref="MinTypoLength"/> Zeichen zusätzlich <c>begriff &lt;% "SearchText"</c>
/// (<c>word_similarity</c> ≥ <c>pg_trgm.word_similarity_threshold</c>, Standard 0,6, über den Trigramm-Index), der Wert
/// geht in den Rang ein. So findet „matrx“ „The Matrix“, ein fehlender Buchstabe in kurzen Wörtern reicht, ein
/// vertauschter meist nicht.</item>
/// </list>
/// Wörter kommen aus <see cref="SearchTerms.Split"/> (nur Buchstaben und Ziffern) und gehen als Parameter in die Abfrage,
/// nie als SQL-Text.
/// </summary>
public sealed class PostgresSearchIndex : ISearchIndex
{
    /// <summary>Ab dieser Länge des gefalteten Begriffs (ohne Leerzeichen) greift der Tippfehler-Rückfall.</summary>
    public const int MinTypoLength = 3;

    public IQueryable<SearchHit> Match(SnugshelfDbContext db, string query)
    {
        ArgumentNullException.ThrowIfNull(db);
        var terms = SearchTerms.Split(query);
        if (terms.Count == 0)
            return db.Database.SqlQuery<SearchHit>($"""SELECT "Id" AS "ItemId", 0::double precision AS "Rank" FROM "Item" WHERE FALSE""");
        // Wörter enthalten nur Buchstaben und Ziffern (SearchTerms), die Anführungszeichen sind trotzdem gesetzt.
        var tsQuery = string.Join(" & ", terms.Select(t => $"'{t}':*"));
        var phrase = string.Join(' ', terms);
        if (terms.Sum(t => t.Length) < MinTypoLength)
            return db.Database.SqlQuery<SearchHit>(
                $"""SELECT "Id" AS "ItemId", ts_rank("SearchVector", to_tsquery('simple', {tsQuery}))::double precision AS "Rank" FROM "Item" WHERE "SearchVector" @@ to_tsquery('simple', {tsQuery})""");
        return db.Database.SqlQuery<SearchHit>(
            $"""
            SELECT i."Id" AS "ItemId", (ts_rank(i."SearchVector", q.tsq) + word_similarity({phrase}, i."SearchText"))::double precision AS "Rank"
            FROM "Item" i, to_tsquery('simple', {tsQuery}) AS q(tsq)
            WHERE i."SearchVector" @@ q.tsq OR {phrase} <% i."SearchText"
            """);
    }
}
