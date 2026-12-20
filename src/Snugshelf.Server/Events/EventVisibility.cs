using Snugshelf.Core.Events;
using Snugshelf.Core.Items;
using Snugshelf.Core.LiveTv;
using Snugshelf.Core.Requests;
using Snugshelf.Core.Users;

namespace Snugshelf.Server.Events;

/// <summary>
/// Entscheidet je Event, wer es sieht (ARCHITECTURE §7 „Sichtbarkeit von Events“). Jedes Event läuft vor der
/// Auslieferung hier durch, auch <c>resync</c> und <c>server-updated</c>. Je Typ ist ein Empfänger-Test Pflicht (§10).
/// </summary>
public interface IEventVisibility
{
    bool CanSee(EventSubscriber subscriber, IClientEvent clientEvent);
}

/// <summary>
/// Item-Events (<see cref="IItemClientEvent"/>, ab M2) prüft <see cref="CanSeeItem"/> über den Sichtbarkeits-Cache mit
/// denselben Regeln wie <c>VisibleItemsFor</c>. Ein neuer Item-Typ bekommt seine Regel als
/// <c>ClientEventTypes.X =&gt; clientEvent is IItemClientEvent item &amp;&amp; CanSeeItem(subscriber, item)</c>.
/// Types without a rule here (addon types) go to <see cref="IClientEventRuleSource"/>.
/// </summary>
public sealed class EventVisibility(IItemVisibilityCache items, IClientEventRuleSource extraRules) : IEventVisibility
{
    public bool CanSee(EventSubscriber subscriber, IClientEvent clientEvent)
    {
        ArgumentNullException.ThrowIfNull(subscriber);
        ArgumentNullException.ThrowIfNull(clientEvent);
        return clientEvent.EventType switch
        {
            ClientEventTypes.Notice or ClientEventTypes.Job or ClientEventTypes.ImportProgress or ClientEventTypes.CleanupRun => subscriber.IsAdmin,
            ClientEventTypes.ServerUpdated or ClientEventTypes.Resync or ClientEventTypes.AddonsChanged => true,
            ClientEventTypes.Item or ClientEventTypes.ItemMerged or ClientEventTypes.CleanupCandidate =>
                clientEvent is IItemClientEvent item ? CanSeeItem(subscriber, item) : subscriber.IsAdmin,
            // Fremder Status geht auch an Admins nicht (Privatsphäre), nur der Probe-Test ohne User sieht die Regel.
            ClientEventTypes.ItemState => clientEvent is ItemStateChangedEvent state ? state.UserId == subscriber.UserId : subscriber.IsAdmin,
            ClientEventTypes.LibraryChanged => clientEvent is LibraryChangedEvent library
                ? (library.UserId is not { } owner || owner == subscriber.UserId) && (subscriber.IsAdmin || CanSeeLibrary(subscriber, library.LibraryId))
                : subscriber.IsAdmin,
            // Sessions (M3): eigene und für Admins alle. Fortschritt nur der eigene User (D81 M-3), ohne User nur der Probe-Test.
            ClientEventTypes.Session => subscriber.IsAdmin || (clientEvent is SessionClientEvent session && session.UserId == subscriber.UserId),
            ClientEventTypes.Progress => clientEvent is ProgressClientEvent progress ? progress.UserId == subscriber.UserId : subscriber.IsAdmin,
            // Admins see every channel, so a narrowing (removed with an audience) is not a removal for them.
            ClientEventTypes.Channel => clientEvent is ChannelClientEvent channel
                ? subscriber.IsAdmin ? channel.Change != ChannelChange.Removed || channel.Audience is null : CanSeeChannel(subscriber, channel)
                : subscriber.IsAdmin,
            ClientEventTypes.SidebarOrder => clientEvent is SidebarOrderChangedEvent order ? order.UserId == subscriber.UserId : subscriber.IsAdmin,
            ClientEventTypes.HomeCarousel => clientEvent is HomeCarouselChangedEvent carousel ? carousel.UserId == subscriber.UserId : subscriber.IsAdmin,
            ClientEventTypes.UserLanguage => clientEvent is UserLanguageChangedEvent language ? language.UserId == subscriber.UserId : subscriber.IsAdmin,
            ClientEventTypes.ThemeLanguage => clientEvent is ThemeLanguageChangedEvent theme ? theme.UserId == subscriber.UserId : subscriber.IsAdmin,
            ClientEventTypes.Notification => clientEvent is NotificationClientEvent notification ? notification.UserId == subscriber.UserId : subscriber.IsAdmin,
            ClientEventTypes.NotificationPrefs => clientEvent is NotificationPrefsClientEvent prefs ? prefs.UserId == subscriber.UserId : subscriber.IsAdmin,
            ClientEventTypes.HomeShelves => clientEvent is HomeShelvesChangedEvent shelves ? shelves.UserId == subscriber.UserId : subscriber.IsAdmin,
            ClientEventTypes.UserBlocks => clientEvent is UserBlocksChangedEvent blocks ? blocks.UserId == subscriber.UserId : subscriber.IsAdmin,
            ClientEventTypes.RequestChanged => subscriber.IsAdmin || (clientEvent is RequestChangedClientEvent request && request.UserId == subscriber.UserId),
            // Ein Typ ohne Regel geht an niemanden: lieber ein fehlendes Event als ein fremdes.
            _ => extraRules.CanSee(subscriber.UserId, subscriber.IsAdmin, clientEvent),
        };
    }

    /// <summary>Admins immer, sonst nach der Sicht des Users im Cache (unbekannter User: niemand).</summary>
    public bool CanSeeItem(EventSubscriber subscriber, IItemClientEvent clientEvent)
    {
        ArgumentNullException.ThrowIfNull(subscriber);
        ArgumentNullException.ThrowIfNull(clientEvent);
        return subscriber.IsAdmin
            || (items.GetViewer(subscriber.UserId) is { } viewer && viewer.CanSee(clientEvent.LibraryId, clientEvent.EffectiveAgeRating));
    }

    private bool CanSeeLibrary(EventSubscriber subscriber, Guid libraryId) =>
        items.GetViewer(subscriber.UserId) is { } viewer && viewer.LibraryIds.Contains(libraryId);

    /// <summary>
    /// <c>updated</c> and <c>programs</c>: whoever passes the audience after the change. <c>removed</c>: whoever passed it
    /// before and does not pass it after (null passes nobody). Unknown user: nobody.
    /// </summary>
    private bool CanSeeChannel(EventSubscriber subscriber, ChannelClientEvent clientEvent)
    {
        if (items.GetViewer(subscriber.UserId) is not { } viewer)
            return false;
        var after = clientEvent.Audience is { } audience && ChannelAccess.CanSee(viewer, audience);
        return clientEvent.Change == ChannelChange.Removed
            ? !after && clientEvent.Before is { } before && ChannelAccess.CanSee(viewer, before)
            : after;
    }
}
