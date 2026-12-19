using System.ComponentModel;
using Snugshelf.Core.Entities;
using Snugshelf.Core.Items;

namespace Snugshelf.Core.Cleanup;

/// <summary>
/// Hinweis der Lösch-Regeln an einem Item (M4 Welle 0b, Review H-4): <see cref="DeleteAt"/> und <see cref="Action"/> des
/// frühesten aktiven Kandidaten (<c>Pending</c>/<c>Executing</c>, am Item oder an einer seiner Versionen),
/// <see cref="KeptByMe"/> = eigene, nicht abgelaufene Behalten-Markierung, <see cref="KeptByMeUntil"/> = deren Ablauf
/// (<c>null</c> ohne Ende oder ohne eigene Markierung), <see cref="Locked"/> = Admin-Schutz.
/// <see cref="RuleNames"/> nur für Admins, sonst <c>null</c>. Nie Notiz oder fremde User.
/// </summary>
public sealed record CleanupBadge(
    DateTimeOffset? DeleteAt,
    CleanupAction? Action,
    bool KeptByMe,
    [property: Description("Expiry of the caller's own unexpired keep mark (not the admin lock). Null when the caller's mark has no end "
        + "or when the caller does not keep the item.")]
    DateTimeOffset? KeptByMeUntil,
    bool Locked,
    IReadOnlyList<string>? RuleNames);

/// <summary>
/// Hinweise für eine Seite von Items, ein Aufruf je Seite (<c>ItemService</c> für <c>ItemCard.DeleteAt</c> und
/// <c>ItemView.Cleanup</c>), Umsetzung <c>Data/Cleanup/ItemCleanupInfo</c>. Items ohne Kandidat und Markierung fehlen im Ergebnis.
/// Die Sichtbarkeit der Items prüft der Aufrufer.
/// </summary>
public interface IItemCleanupInfo
{
    Task<IReadOnlyDictionary<Guid, CleanupBadge>> GetAsync(ItemViewer viewer, IReadOnlyCollection<Guid> itemIds, CancellationToken cancellationToken);
}

/// <summary>Schlüssel des Hubs „Bald gelöscht“ auf <c>/home</c> (Text <c>browse.hubs.soon-deleted</c>); den <c>IHomeHub</c> registriert <c>m4-candidates</c>.</summary>
public static class CleanupHubs
{
    public const string SoonDeleted = "soon-deleted";
}
