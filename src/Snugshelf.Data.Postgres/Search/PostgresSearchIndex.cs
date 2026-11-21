using Microsoft.EntityFrameworkCore;
using Snugshelf.Data.Search;

namespace Snugshelf.Data.Postgres.Search;

/// <summary>
/// Suchindex über die berechnete Spalte <c>Item."SearchVector"</c> (<c>to_tsvector('simple', "SearchText")</c>, GIN).
/// Fassung der Welle 0a: Präfix je Wort, alle Wörter müssen vorkommen, Rang aus <c>ts_rank</c>. Tippfehler über
/// <c>pg_trgm</c> ergänzt <c>m2-search</c>.
/// </summary>
public sealed class PostgresSearchIndex : ISearchIndex
{
    public IQueryable<SearchHit> Match(SnugshelfDbContext db, string query)
    {
        ArgumentNullException.ThrowIfNull(db);
        var terms = SearchTerms.Split(query);
        if (terms.Count == 0)
            return db.Database.SqlQuery<SearchHit>($"""SELECT "Id" AS "ItemId", 0::double precision AS "Rank" FROM "Item" WHERE FALSE""");
        // Wörter enthalten nur Buchstaben und Ziffern (SearchTerms), die Anführungszeichen sind trotzdem gesetzt.
        var tsQuery = string.Join(" & ", terms.Select(t => $"'{t}':*"));
        return db.Database.SqlQuery<SearchHit>(
            $"""SELECT "Id" AS "ItemId", ts_rank("SearchVector", to_tsquery('simple', {tsQuery}))::double precision AS "Rank" FROM "Item" WHERE "SearchVector" @@ to_tsquery('simple', {tsQuery})""");
    }
}
