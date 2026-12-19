namespace Snugshelf.Core.Entities;

// Metadaten eines Items (M1 Welle 1, DATA_MODEL „Person/Credit, Genre, Tag, Collection (n:m)“). Die Zuordnungen sind
// Bestandteile des Items (FK CASCADE, D53), die Stammzeilen (Genre, Tag, Person, Collection) teilen sich alle Items und
// werden über NameKey gefunden. Verwaiste Stammzeilen räumt housekeeping ab (Welle 2), sie stören nicht.

/// <summary>Ein Genre („Drama“). <see cref="NameKey"/> = Name in Kleinbuchstaben, eindeutig.</summary>
public sealed class Genre : Entity
{
    public const int MaxNameLength = 100;

    public required string Name { get; set; }

    public required string NameKey { get; set; }
}

/// <summary>Zuordnung Item ↔ Genre.</summary>
public sealed class ItemGenre
{
    public Guid ItemId { get; set; }

    public Guid GenreId { get; set; }
}

/// <summary>Ein Schlagwort (NFO <c>&lt;tag&gt;</c>, TMDB-Keywords). <see cref="NameKey"/> wie bei <see cref="Genre"/>.</summary>
public sealed class Tag : Entity
{
    public const int MaxNameLength = 100;

    public required string Name { get; set; }

    public required string NameKey { get; set; }
}

/// <summary>Zuordnung Item ↔ Tag.</summary>
public sealed class ItemTag
{
    public Guid ItemId { get; set; }

    public Guid TagId { get; set; }
}

/// <summary>
/// Eine Person (Schauspieler, Regie …). Mit <see cref="ProviderId"/> und <see cref="ProviderKey"/> eindeutig über die ID
/// des Metadaten-Anbieters (D166), sonst über <see cref="NameKey"/> (Personen aus NFO ohne ID).
/// </summary>
public sealed class Person : Entity
{
    public const int MaxNameLength = 200;

    public required string Name { get; set; }

    public required string NameKey { get; set; }

    public string? ProviderId { get; set; }

    public string? ProviderKey { get; set; }

    public const int MaxProfilePathLength = 100;

    /// <summary>TMDB-Pfad des Fotos (<c>/abc.jpg</c>, D124), Snugshelf reicht es durch, der Browser spricht nie mit TMDB.</summary>
    public string? ProfilePath { get; set; }

    public const int MaxSearchKeyLength = 300;

    /// <summary>
    /// Gefaltete Wörter des Namens mit führendem Leerzeichen je Wort (<c>" tom hanks"</c>, D124), Suche per
    /// <c>Contains(" " + wort)</c> auf beiden Providern. Setzt nur <c>SnugshelfDbContext</c> beim Speichern.
    /// </summary>
    public string SearchKey { get; set; } = "";

    public const int MaxBiographyLength = 20000;

    public const int MaxPlaceLength = 300;

    public const int MaxDepartmentLength = 50;

    /// <summary>Biografie von TMDB in der Sprache des Servers, sonst Englisch (D127). Gelesen beim Öffnen der Personenseite.</summary>
    public string? Biography { get; set; }

    public DateOnly? BirthDate { get; set; }

    public DateOnly? DeathDate { get; set; }

    public string? BirthPlace { get; set; }

    /// <summary>TMDB <c>known_for_department</c> (<c>Acting</c>, <c>Directing</c>, …), roh.</summary>
    public string? KnownFor { get; set; }

    /// <summary>Letzter Abruf der Angaben oben (auch ohne Ergebnis), <c>null</c> = nie. Sprache in <see cref="DetailsLanguage"/>.</summary>
    public DateTimeOffset? DetailsFetchedAt { get; set; }

    public string? DetailsLanguage { get; set; }

    /// <summary>Last time a catalogue details page listed this person, at most one write a day; <c>null</c> = never.</summary>
    public DateTimeOffset? CatalogueSeenAt { get; set; }

    public const int MaxPhotoPathLength = 200;

    public const int MaxPhotoBlurHashLength = 128;

    /// <summary>Photo in the image cache, content-addressed by <see cref="ProfilePath"/> (D162), relative to the image store root <c>{Paths:Cache}/images</c>.</summary>
    public string? PhotoPath { get; set; }

    public string? PhotoBlurHash { get; set; }
}

/// <summary>Mitwirkung einer Person an einem Item. Je Item sortiert nach <see cref="Order"/>.</summary>
public sealed class Credit : Entity
{
    public const int MaxRoleLength = 300;

    public Guid ItemId { get; set; }

    public Guid PersonId { get; set; }

    public CreditKind Kind { get; set; }

    /// <summary>Rolle eines Schauspielers bzw. Aufgabe („Director“).</summary>
    public string? Role { get; set; }

    public int Order { get; set; }
}

public enum CreditKind
{
    Actor,
    Director,
    Writer,
    Producer,
}

/// <summary>
/// Eine Sammlung („Der Herr der Ringe – Filmreihe“, NFO <c>&lt;set&gt;</c>, TMDB <c>belongs_to_collection</c>). Since D155
/// also manual and smart collections of one library, shared (<see cref="OwnerUserId"/> <c>null</c>) or personal.
/// <see cref="NameKey"/> and <see cref="ProviderId"/>/<see cref="ProviderKey"/> identify only
/// <see cref="CollectionKind.Provider"/> rows; an NFO set has kind <c>Provider</c> without provider id and key (D166).
/// </summary>
public sealed class Collection : Entity
{
    public const int MaxNameLength = 300;

    public const int MaxFilterJsonLength = 8000;

    public required string Name { get; set; }

    public required string NameKey { get; set; }

    public string? ProviderId { get; set; }

    public string? ProviderKey { get; set; }

    public CollectionKind Kind { get; set; } = CollectionKind.Provider;

    /// <summary>Owner of a personal collection, <c>null</c> = shared (or a TMDB/NFO collection).</summary>
    public Guid? OwnerUserId { get; set; }

    /// <summary>Library of a manual or smart collection, <c>null</c> for TMDB/NFO collections.</summary>
    public Guid? LibraryId { get; set; }

    /// <summary>Saved grid filter of a smart collection, evaluated at read time.</summary>
    public string? FilterJson { get; set; }

    public DateTimeOffset? CreatedAt { get; set; }
}

public enum CollectionKind
{
    /// <summary>From a metadata provider or an NFO set, linked by the refresh.</summary>
    Provider,
    Manual,
    Smart,
}

/// <summary>Zuordnung Item ↔ Sammlung.</summary>
public sealed class ItemCollection
{
    public Guid ItemId { get; set; }

    public Guid CollectionId { get; set; }

    /// <summary>Order inside a manual collection, ascending, with gaps.</summary>
    public int? Position { get; set; }

    /// <summary>Who added the item to a manual collection, <c>null</c> for TMDB/NFO links or after that user was deleted.</summary>
    public Guid? AddedByUserId { get; set; }
}
