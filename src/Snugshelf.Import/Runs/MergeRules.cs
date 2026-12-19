using Snugshelf.Core.Entities;
using Snugshelf.Core.Import;

namespace Snugshelf.Import.Runs;

/// <summary>
/// Benutzerstatus eines Items, wie die Merge-Regeln ihn sehen (IMPORT „Zusammenführen“). <see cref="LastPlayedAt"/> ist der
/// spätere Wert aus <c>UserItemState.LastPlayedAt</c> und <c>LastResumedAt</c>.
/// </summary>
public sealed record SnugshelfState(bool Watched, DateTimeOffset? WatchedChangedAt, long PositionTicks, DateTimeOffset? LastPlayedAt, int? Rating)
{
    public static SnugshelfState Empty { get; } = new(false, null, 0, null, null);

    public static SnugshelfState From(UserItemState state)
    {
        ArgumentNullException.ThrowIfNull(state);
        return new(state.Watched, state.WatchedChangedAt, state.PositionTicks, MergeRules.Later(state.LastPlayedAt, state.LastResumedAt), state.Rating);
    }
}

/// <summary>
/// Merge-Regeln als reine Funktion <c>(SnugshelfState, ImportedSourceState) → neuer State</c> (IMPORT „Zusammenführen“, D13):
/// nie neuere Snugshelf-Daten überschreiben. <c>PlayCount</c> und <c>LastPlayedAt</c> schreibt im Lauf nur
/// <c>IPlayCountRebuilder</c> (Events + Offsets, D31). <see cref="SnugshelfState.LastPlayedAt"/> im Ergebnis ist das Maximum,
/// damit zweimal anwenden gleich einmal anwenden ist.
/// </summary>
public static class MergeRules
{
    public static SnugshelfState Apply(SnugshelfState current, ImportedSourceState imported)
    {
        ArgumentNullException.ThrowIfNull(current);
        ArgumentNullException.ThrowIfNull(imported);
        var watched = current.Watched;
        var changedAt = current.WatchedChangedAt;
        if (imported.WatchedAt is { } at)
        {
            // Die Quelle gewinnt nur mit einem neueren Zeitpunkt: ein bewusstes „ungesehen“ in Snugshelf bleibt.
            if (changedAt is null || at > changedAt)
            {
                watched = imported.Watched;
                changedAt = at;
            }
        }
        else if (imported.Watched && !watched && changedAt is null)
        {
            // Zeitpunkt unbekannt: setzt nur „gesehen“ auf ein nie geändertes Item, nie etwas zurück.
            watched = true;
            changedAt = imported.LastPlayedAt;
        }

        var position = current.PositionTicks;
        if (!watched && imported.LastPlayedAt is { } played && (current.LastPlayedAt is null || played > current.LastPlayedAt))
            position = imported.PositionTicks;

        return new SnugshelfState(watched, changedAt, position, Later(current.LastPlayedAt, imported.LastPlayedAt), current.Rating ?? imported.Rating);
    }

    internal static DateTimeOffset? Later(DateTimeOffset? a, DateTimeOffset? b) =>
        (a, b) switch
        {
            ({ } x, { } y) => x >= y ? x : y,
            ({ } x, null) => x,
            (null, var y) => y,
        };
}

/// <summary>Offset je <c>ImportRecord</c> (D31): fängt Quellen ab, deren <c>PlayCount</c> größer ist als ihre Historie.</summary>
public static class PlayOffsets
{
    /// <summary><c>max(0, Quell-PlayCount − Import-Events dieser Quelle mit demselben SourceItemKey für den User am Item)</c>.</summary>
    public static int Compute(int sourcePlayCount, int eventsAtItem) => Math.Max(0, sourcePlayCount - eventsAtItem);
}
