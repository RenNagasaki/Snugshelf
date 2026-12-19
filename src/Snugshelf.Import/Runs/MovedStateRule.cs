using Snugshelf.Core.Import;

namespace Snugshelf.Import.Runs;

/// <summary>Was am vorigen Item noch einen Wert stützt, nachdem ein Record umgezogen ist (Events und andere Records des Users).</summary>
/// <param name="Watched">Ein verbliebenes Event des Users am Item oder ein anderer Record dort mit <c>watched</c>.</param>
/// <param name="Rating">Ein anderer Record des Users am Item mit derselben Bewertung.</param>
public sealed record RemainingSupport(bool Watched, bool Rating);

/// <summary>
/// Altwerte am vorigen Item, wenn ein Quell-Item das Item wechselt oder seinen Treffer verliert (IMPORT „Neuabgleich“ ›
/// „UserItemState beider Items“, D31, D47): Werte, die aus dem umgezogenen Record stammen (gleich seinem
/// <c>SourceState</c>) und die nichts anderes stützt, fallen weg. <c>Watched</c> nur, wenn auch <c>WatchedChangedAt</c> der
/// Zeitpunkt aus dem Import ist (sonst hat Snugshelf es danach selbst gesetzt), <c>PositionTicks</c> und <c>Rating</c> aus
/// dem Import werden geleert. <c>PlayCount</c>/<c>LastPlayedAt</c> baut danach <c>IPlayCountRebuilder</c> neu.
/// </summary>
public static class MovedStateRule
{
    public static SnugshelfState Apply(SnugshelfState current, ImportedSourceState moved, RemainingSupport support)
    {
        ArgumentNullException.ThrowIfNull(current);
        ArgumentNullException.ThrowIfNull(moved);
        ArgumentNullException.ThrowIfNull(support);
        var watched = current.Watched;
        var changedAt = current.WatchedChangedAt;
        if (watched && moved.Watched && !support.Watched && changedAt is not null
            && (changedAt == moved.WatchedAt || (moved.WatchedAt is null && changedAt == moved.LastPlayedAt)))
        {
            watched = false;
            changedAt = null;
        }
        var position = moved.PositionTicks > 0 && current.PositionTicks == moved.PositionTicks ? 0 : current.PositionTicks;
        var rating = moved.Rating is { } r && current.Rating == r && !support.Rating ? null : current.Rating;
        return current with { Watched = watched, WatchedChangedAt = changedAt, PositionTicks = position, Rating = rating };
    }
}
