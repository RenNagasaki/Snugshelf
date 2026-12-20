namespace Snugshelf.Core.Events;

/// <summary>
/// Ein Domain-Event, das auch Clients über <c>GET /api/v1/events</c> (SSE) bekommen. Wer es sieht, entscheidet
/// allein <c>IEventVisibility</c> im Host (ARCHITECTURE §7 „Sichtbarkeit von Events“), je Typ mit Test.
/// </summary>
public interface IClientEvent : IDomainEvent
{
    /// <summary>SSE-Feld <c>event</c>, einer der Werte aus <see cref="ClientEventTypes"/>.</summary>
    string EventType { get; }

    /// <summary>Wird als JSON ins SSE-Feld <c>data</c> geschrieben.</summary>
    object Data { get; }
}

/// <summary>
/// Ein Client-Event über ein Item (M2: Item geändert/hinzugefügt, M4: Kandidaten). <c>EventVisibility</c> prüft es je
/// Empfänger über <c>IItemVisibilityCache</c> mit denselben Regeln wie <c>VisibleItemsFor</c>, ohne DB-Abfrage je Event.
/// </summary>
public interface IItemClientEvent : IClientEvent
{
    Guid LibraryId { get; }

    Guid ItemId { get; }

    int? EffectiveAgeRating { get; }
}

/// <summary>Alle Event-Typen, die Clients sehen können. Ein neuer Typ braucht eine Regel in <c>EventVisibility</c>.</summary>
public static class ClientEventTypes
{
    /// <summary>Admin-Hinweis neu, wiederholt oder bestätigt. Nur Admins.</summary>
    public const string Notice = "notice";

    /// <summary>Job angelegt, Zustand oder Fortschritt geändert (Aufgaben-Seite, D58). Nur Admins.</summary>
    public const string Job = "job";

    /// <summary>Die Server-Version hat sich seit der letzten Event-ID des Clients geändert. Alle angemeldeten User.</summary>
    public const string ServerUpdated = "server-updated";

    /// <summary>Verpasste Events lassen sich nicht nachliefern, der Client lädt seine Daten neu. Alle angemeldeten User.</summary>
    public const string Resync = "resync";

    /// <summary>Item hinzugefügt oder geändert (M2). Wer das Item sieht (<c>EventVisibility.CanSeeItem</c>).</summary>
    public const string Item = "item";

    /// <summary>Item zusammengeführt, alte ID → Ziel (D67, M2). Wer das Ziel sieht.</summary>
    public const string ItemMerged = "item-merged";

    /// <summary>Benutzerstatus geändert (M2). Nur der eigene User.</summary>
    public const string ItemState = "item-state";

    /// <summary>Viele Items einer Bibliothek geändert (Drossel, M2). Wer Zugriff auf die Bibliothek hat.</summary>
    public const string LibraryChanged = "library-changed";

    /// <summary>Session gestartet, aktiv/ruhend oder beendet mit <c>endReason</c> (D30, D35, M3). Der eigene User und Admins.</summary>
    public const string Session = "session";

    /// <summary>Fortschritt einer Session (Weiterschauen in anderen Tabs, M3, D81 M-3). Nur der eigene User, auch nicht Admins.</summary>
    public const string Progress = "progress";

    /// <summary>Fortschritt und Zähler eines Import-Laufs oder Neuabgleichs (M3.5, ARCHITECTURE §7 „Import-Fortschritt“). Nur Admins.</summary>
    public const string ImportProgress = "import-progress";

    /// <summary>Zustand eines Lösch-Kandidaten an einem Item (M4). Wer das Item sieht, ohne User und Notiz.</summary>
    public const string CleanupCandidate = "cleanup-candidate";

    /// <summary>Lauf einer Lösch-Regel begonnen, angehalten oder beendet (M4). Nur Admins.</summary>
    public const string CleanupRun = "cleanup-run";

    /// <summary>Channel or its programs changed, or channel removed (M6). Whoever may see it (<c>ChannelAccess</c>); <c>removed</c> to who saw it before.</summary>
    public const string Channel = "channel";

    /// <summary>A media request was created, changed status or was cancelled (D146). The owner and admins.</summary>
    public const string RequestChanged = "request-changed";

    /// <summary>The own sidebar order changed (D150), other tabs and devices follow. Only the own user.</summary>
    public const string SidebarOrder = "sidebar-order";

    /// <summary>The own home carousel choice changed (D152), other tabs and devices follow. Only the own user.</summary>
    public const string HomeCarousel = "home-carousel";

    /// <summary>The own user language changed (D162), other tabs and devices switch the UI language. Only the own user.</summary>
    public const string UserLanguage = "user-language";

    /// <summary>The own theme option changed (D162), other tabs and devices refetch item views. Only the own user.</summary>
    public const string ThemeLanguage = "theme-language";

    /// <summary>The own notification box changed (D155): created, read, read-all or deleted. Only the own user.</summary>
    public const string Notification = "notification";

    /// <summary>The own notification switches changed (D155), other tabs and devices follow. Only the own user.</summary>
    public const string NotificationPrefs = "notification-prefs";

    /// <summary>The own home shelves changed (VIEWS.md 8.2 <c>settings/sections</c>), other tabs and devices follow. Only the own user.</summary>
    public const string HomeShelves = "home-shelves";
    /// <summary>The own blocks changed (VIEWS.md 8.2): a user was blocked or unblocked. Only the own user.</summary>
    public const string UserBlocks = "user-blocks";

    /// <summary>An addon was enabled or disabled (D168 (5)): its view contributions appear or go at once. Every signed-in user.</summary>
    public const string AddonsChanged = "addons-changed";
}

/// <summary>
/// Client event <c>addons-changed</c> (D168 (5)): an admin enabled or disabled <see cref="AddonId"/>; its routes, slot
/// sections, navigation entries and settings tabs follow at once, so views stale on it reload. Every signed-in user.
/// </summary>
public sealed record AddonsChangedEvent(string AddonId, bool Enabled) : IClientEvent
{
    public string EventType => ClientEventTypes.AddonsChanged;

    public object Data => new { addonId = AddonId, enabled = Enabled };
}
