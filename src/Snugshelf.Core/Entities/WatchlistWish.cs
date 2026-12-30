namespace Snugshelf.Core.Entities;

/// <summary>Art eines Titels aus Discover (D127), als Text gespeichert.</summary>
public enum DiscoverKind
{
    Movie,
    Show,
}

/// <summary>
/// Merklisten-Eintrag für einen Titel, der noch in keiner sichtbaren Bibliothek steht (Discover, D127). Titel, Jahr und
/// Poster sind eine Kopie von TMDB beim Merken, damit die Merkliste ohne TMDB lesbar bleibt. Kommt der Titel ins Regal,
/// wird daraus <c>UserItemState.WatchlistAddedAt</c> am Item (mit <see cref="AddedAt"/>) und der Eintrag verschwindet.
/// </summary>
public sealed class WatchlistWish : Entity
{
    public const int MaxTitleLength = 300;

    public Guid UserId { get; set; }

    public DiscoverKind Kind { get; set; }

    public required string CatalogueProvider { get; set; }

    public required string CatalogueKey { get; set; }

    public required string Title { get; set; }

    public int? Year { get; set; }

    /// <summary>The stored poster of the catalogue provider (TMDB: <c>/abc.jpg</c>, else the image key).</summary>
    public string? PosterPath { get; set; }

    public DateTimeOffset AddedAt { get; set; }
}
