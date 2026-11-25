using Snugshelf.Core.Entities;
using Snugshelf.Core.Items;

namespace Snugshelf.Cleanup.Rules;

// Eingaben der reinen Auswertung (DELETION_RULES §Tests: „(Item-Snapshot, UserStates, KeepMarks, Now) → Match + Begründung“).
// Der Matcher lädt sie aus der DB, die Tests bauen sie von Hand.

/// <summary>Eine nicht entfernte Version mit ihren Dateien (Bytes, Ordner der Bibliothek).</summary>
public sealed record CleanupVersionSnapshot(Guid Id, Guid ItemId, long Bytes, int? Width, int? Height, long? Bitrate, IReadOnlyList<Guid> FolderIds);

/// <summary>
/// Ein Item, wie die Auswertung es sieht. <see cref="ReactivatedAt"/> ist schon die wirksame Reaktivierung (Maximum über
/// das Item und seine Vorfahren), Namen von Genre, Tag und Sammlung in der Vergleichsform (<see cref="CleanupNames.Key"/>).
/// </summary>
public sealed record CleanupItemSnapshot(
    Guid Id,
    Guid LibraryId,
    ItemKind Kind,
    string Title,
    DateTimeOffset AddedAt,
    DateTimeOffset? ReactivatedAt = null,
    int? Year = null,
    int? Rating = null,
    int? EffectiveAgeRating = null,
    SeriesStatus? SeriesStatus = null,
    IReadOnlySet<string>? Genres = null,
    IReadOnlySet<string>? Tags = null,
    IReadOnlySet<string>? Collections = null,
    IReadOnlyList<CleanupVersionSnapshot>? Versions = null)
{
    public IReadOnlySet<string> GenreKeys => Genres ?? CleanupNames.None;

    public IReadOnlySet<string> TagKeys => Tags ?? CleanupNames.None;

    public IReadOnlySet<string> CollectionKeys => Collections ?? CleanupNames.None;

    public IReadOnlyList<CleanupVersionSnapshot> ActiveVersions => Versions ?? [];
}

/// <summary>
/// Eine Einheit der Regel (Scope): das Item, bei <c>MediaVersion</c> die Version, seine Vorfahren (für Tags, Sammlungen,
/// Serienstatus, Jahr) und die Blätter, über die Historie aggregiert wird (Film/Episode: das Item selbst, Staffel: ihre
/// Episoden, Serie: alle Episoden).
/// </summary>
public sealed record CleanupUnit(
    CleanupItemSnapshot Item,
    IReadOnlyList<CleanupItemSnapshot> Leaves,
    IReadOnlyList<CleanupItemSnapshot>? Ancestors = null,
    CleanupVersionSnapshot? Version = null)
{
    public IReadOnlyList<CleanupItemSnapshot> Parents => Ancestors ?? [];

    /// <summary>Versionen, über die Größe und Auflösung zählen: die eine Version, sonst alle der Blätter.</summary>
    public IReadOnlyList<CleanupVersionSnapshot> Versions =>
        Version is { } version ? [version] : [.. Leaves.SelectMany(l => l.ActiveVersions)];

    public long Bytes => Versions.Sum(v => v.Bytes);
}

/// <summary>
/// Stand eines Users an einem Item (<c>UserItemState</c>). <see cref="PlaysAfterReactivation"/>: PlayEvents nach der
/// wirksamen Reaktivierung (nur bei reaktivierten Items gesetzt, sonst zählt <see cref="PlayCount"/>).
/// </summary>
public sealed record CleanupUserState(
    bool Watched = false,
    DateTimeOffset? WatchedChangedAt = null,
    DateTimeOffset? LastPlayedAt = null,
    int PlayCount = 0,
    int? Rating = null,
    int? PlaysAfterReactivation = null);

/// <summary>Ein User der Zählmenge (D27): Sicht (<see cref="ItemViewer"/>) und die Regel-Bibliotheken, in denen er zählt.</summary>
public sealed record CleanupCountedUser(Guid UserId, ItemViewer Viewer, IReadOnlySet<Guid> Libraries)
{
    /// <summary>Zählt er für ein Item dieser Bibliothek mit dieser Freigabe?</summary>
    public bool CountsFor(CleanupItemSnapshot item) => Libraries.Contains(item.LibraryId) && Viewer.CanSee(item.LibraryId, item.EffectiveAgeRating);
}

/// <summary>Ausnahme für die Auswertung: Behalten-Markierung (aus <c>IKeepExceptions</c>) mit den Usern, die markiert haben.</summary>
public sealed record CleanupKeep(bool Locked, IReadOnlyList<Guid> UserIds);

/// <summary>
/// Was über alle Einheiten eines Laufs gleich ist. <see cref="FolderFreePercent"/>: freier Platz je Bibliotheksordner
/// (Auslöser <c>diskFreePercent</c>), <c>null</c> = nicht messbar.
/// </summary>
public sealed record CleanupEvaluationContext(
    CleanupRule Rule,
    Snugshelf.Core.Cleanup.CleanupConditionNode Conditions,
    IReadOnlyList<CleanupCountedUser> Users,
    DateTimeOffset Now,
    IReadOnlyDictionary<Guid, double?>? FolderFreePercent = null);

/// <summary>Was die Auswertung je Einheit außerhalb der Snapshots braucht (aus DB, Sessions, *arr, Dateisystem).</summary>
public sealed record CleanupUnitFacts(
    IReadOnlyDictionary<(Guid ItemId, Guid UserId), CleanupUserState> States,
    CleanupKeep? Keep = null,
    bool ActivePlayback = false,
    CleanupArrState ArrMonitored = default);

/// <summary>Monitored-Stand eines Items in *arr: unbekannt (Instanz nicht erreichbar), ja, nein (auch: kein Eintrag, keine Instanz).</summary>
public readonly record struct CleanupArrState(bool Known, bool Monitored)
{
    public static CleanupArrState Unknown => default;

    public static CleanupArrState Of(bool monitored) => new(true, monitored);
}

/// <summary>
/// Ergebnis je Einheit. <see cref="Matched"/> nur, wenn die Bedingungen wahr sind und keine Ausnahme greift.
/// <see cref="ConditionsMet"/>: Bedingungen wahr (auch wenn eine Ausnahme die Einheit hält). <see cref="Reasons"/>: Felder
/// der wahren Bedingungen, die den Baum tragen (Reihenfolge wie im Baum), bei unbekanntem Ergebnis der Code der Ursache.
/// <see cref="Held"/>: Grund, warum eine sonst treffende Einheit ausgenommen ist (<see cref="CleanupHoldReasons"/>).
/// </summary>
public sealed record CleanupVerdict(
    bool Matched,
    bool ConditionsMet,
    bool Unknown,
    IReadOnlyList<string> Reasons,
    IReadOnlyList<Guid> WaitingFor,
    string? Held,
    CleanupKeep? Keep);

/// <summary>Warum eine treffende Einheit ausgenommen ist (DELETION_RULES §Ausnahmen).</summary>
public static class CleanupHoldReasons
{
    public const string Keep = "keep";
    public const string ActivePlayback = "activePlayback";
    public const string Continuing = "continuing";
}

/// <summary>Vergleichsform von Genre-, Tag- und Sammlungsnamen (wie <c>Metadata.Refresh.MetadataLinks.Key</c>, das hier nicht erreichbar ist).</summary>
public static class CleanupNames
{
    public static readonly IReadOnlySet<string> None = new HashSet<string>(StringComparer.Ordinal);

    public static string Key(string name)
    {
        ArgumentNullException.ThrowIfNull(name);
        return name.Trim().ToLowerInvariant();
    }

    public static IReadOnlySet<string> Keys(params string[] names) => new HashSet<string>(names.Select(Key), StringComparer.Ordinal);
}
