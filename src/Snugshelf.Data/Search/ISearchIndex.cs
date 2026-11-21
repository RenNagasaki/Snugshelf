using Snugshelf.Core.Items;

namespace Snugshelf.Data.Search;

/// <summary>Ein Treffer des Suchindex. Höherer <see cref="Rank"/> = besser. Klasse statt Record für <c>SqlQuery</c>.</summary>
public sealed class SearchHit
{
    public Guid ItemId { get; set; }

    public double Rank { get; set; }
}

/// <summary>
/// Suchindex über die Titel der Items (M2 Welle 0a, DATABASE.md „Fähigkeiten“). Nur lesend: Gepflegt wird der Index
/// ausschließlich in der DB (Postgres: berechnete <c>tsvector</c>-Spalte aus <c>Item.SearchText</c>, SQLite: FTS5-Tabelle
/// <c>ItemSearch</c> mit Triggern), kein Modul ruft ihn beim Schreiben. Umsetzung je Provider, Zugang über
/// <see cref="IDatabaseProvider.CreateSearchIndex"/>.
/// <para>Sichtbarkeit kennt der Index nicht: Der Aufrufer verknüpft die Treffer mit <c>db.VisibleItemsFor(viewer)</c>.</para>
/// </summary>
public interface ISearchIndex
{
    /// <summary>
    /// Treffer für <paramref name="query"/> als zusammensetzbare Abfrage. Der Begriff wird wie der Index gefaltet
    /// (<see cref="TextKeys.Fold"/>) und nie roh in die Syntax der DB übernommen. Leerer Begriff → keine Treffer.
    /// </summary>
    IQueryable<SearchHit> Match(SnugshelfDbContext db, string query);
}

/// <summary>Zerlegt einen Suchbegriff in gefaltete Wörter, ohne Zeichen, die eine Volltext-Syntax deuten könnte.</summary>
public static class SearchTerms
{
    public const int MaxTerms = 8;

    public static IReadOnlyList<string> Split(string? query)
    {
        var folded = TextKeys.Fold(query);
        var terms = new List<string>();
        foreach (var raw in folded.Split(' ', StringSplitOptions.RemoveEmptyEntries))
        {
            var term = new string([.. raw.Where(char.IsLetterOrDigit)]);
            if (term.Length > 0 && !terms.Contains(term, StringComparer.Ordinal))
                terms.Add(term);
            if (terms.Count == MaxTerms)
                break;
        }
        return terms;
    }
}
