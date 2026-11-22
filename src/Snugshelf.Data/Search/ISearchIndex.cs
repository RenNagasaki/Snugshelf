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

/// <summary>
/// Zerlegt einen Suchbegriff in gefaltete Wörter aus Buchstaben und Ziffern. Jedes andere Zeichen trennt (Bindestrich,
/// Apostroph, Doppelpunkt, Anführungszeichen), wie die Tokenizer beider Indizes („Spider-Man“ → <c>spider</c>, <c>man</c>),
/// damit bleibt nichts übrig, das eine Volltext-Syntax deuten könnte.
/// </summary>
public static class SearchTerms
{
    public const int MaxTerms = 8;

    public static IReadOnlyList<string> Split(string? query)
    {
        var folded = TextKeys.Fold(query);
        var terms = new List<string>();
        var start = -1;
        for (var i = 0; i <= folded.Length && terms.Count < MaxTerms; i++)
        {
            var word = i < folded.Length && char.IsLetterOrDigit(folded[i]);
            if (word && start < 0)
                start = i;
            if (word || start < 0)
                continue;
            var term = folded[start..i];
            start = -1;
            if (!terms.Contains(term, StringComparer.Ordinal))
                terms.Add(term);
        }
        return terms;
    }
}
