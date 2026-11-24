using Snugshelf.Core.Entities;
using Snugshelf.Core.Import;
using Snugshelf.Import.Runs;

namespace Snugshelf.Import.Tests.Runs;

/// <summary>Merge-Regeln als reine Funktion, tabellengetrieben (IMPORT „Zusammenführen“, „Tests“, D13, D31).</summary>
public class MergeRulesTests
{
    private static readonly DateTimeOffset T0 = new(2026, 11, 1, 12, 0, 0, TimeSpan.Zero);

    private static DateTimeOffset? Day(int? n) => n is { } d ? T0.AddDays(d) : null;

    /// <summary>
    /// Zeilen: Snugshelf (gesehen, geändert am, Position, zuletzt, Bewertung), Quelle (gesehen, gesehen am, zuletzt, Position,
    /// Bewertung), erwartet (gesehen, geändert am, Position, Bewertung).
    /// </summary>
    public static TheoryData<string, bool, int?, long, int?, int?, bool, int?, int?, long, int?, bool, int?, long, int?> Table() => new()
    {
        // Name, S.watched, S.changed, S.pos, S.last, S.rating, Q.watched, Q.watchedAt, Q.last, Q.pos, Q.rating, E.watched, E.changed, E.pos, E.rating
        { "leerer Stand übernimmt alles", false, null, 0, null, null, true, 3, 3, 0, 80, true, 3, 0, 80 },
        { "bewusst ungesehen bleibt ungesehen", false, 5, 0, null, null, true, 3, 3, 0, null, false, 5, 0, null },
        { "neueres gesehen der Quelle gewinnt", false, 2, 0, null, null, true, 3, 3, 0, null, true, 3, 0, null },
        { "älteres ungesehen setzt nichts zurück", true, 5, 0, 5, null, false, 3, 3, 0, null, true, 5, 0, null },
        { "neueres ungesehen der Quelle gewinnt", true, 2, 0, 2, null, false, 3, 3, 0, null, false, 3, 0, null },
        { "ohne Zeitpunkt nur gesehen auf ein nie geändertes", false, null, 0, null, null, true, null, 4, 0, null, true, 4, 0, null },
        { "ohne Zeitpunkt nie zurück", true, 2, 0, 2, null, false, null, 4, 0, null, true, 2, 0, null },
        { "Position nur von einer neueren Quelle", false, null, 100, 5, null, false, null, 3, 900, null, false, null, 100, null },
        { "Position einer neueren Quelle", false, null, 100, 2, null, false, null, 3, 900, null, false, null, 900, null },
        { "keine Position bei gesehen", true, 1, 0, 1, null, false, null, 3, 900, null, true, 1, 0, null },
        { "Bewertung nur, wenn leer", false, null, 0, null, 40, false, null, null, 0, 90, false, null, 0, 40 },
    };

    [Theory]
    [MemberData(nameof(Table))]
    public void Applies_the_table(string name, bool sWatched, int? sChanged, long sPos, int? sLast, int? sRating,
        bool qWatched, int? qWatchedAt, int? qLast, long qPos, int? qRating, bool eWatched, int? eChanged, long ePos, int? eRating)
    {
        var current = new SnugshelfState(sWatched, Day(sChanged), sPos, Day(sLast), sRating);
        var imported = new ImportedSourceState(qWatched, Day(qWatchedAt), Day(qLast), 1, qPos, qRating);

        var merged = MergeRules.Apply(current, imported);

        Assert.True(eWatched == merged.Watched, name);
        Assert.Equal(Day(eChanged), merged.WatchedChangedAt);
        Assert.Equal(ePos, merged.PositionTicks);
        Assert.Equal(eRating, merged.Rating);
    }

    [Theory]
    [MemberData(nameof(Table))]
    public void Twice_is_once(string name, bool sWatched, int? sChanged, long sPos, int? sLast, int? sRating,
        bool qWatched, int? qWatchedAt, int? qLast, long qPos, int? qRating, bool eWatched, int? eChanged, long ePos, int? eRating)
    {
        _ = (eWatched, eChanged, ePos, eRating);
        var imported = new ImportedSourceState(qWatched, Day(qWatchedAt), Day(qLast), 2, qPos, qRating);
        var once = MergeRules.Apply(new SnugshelfState(sWatched, Day(sChanged), sPos, Day(sLast), sRating), imported);

        Assert.True(once == MergeRules.Apply(once, imported), name);
    }

    [Fact]
    public void Last_played_is_the_maximum()
    {
        var merged = MergeRules.Apply(SnugshelfState.Empty with { LastPlayedAt = T0.AddDays(5) }, new ImportedSourceState(false, null, T0.AddDays(3), 1, 0, null));

        Assert.Equal(T0.AddDays(5), merged.LastPlayedAt);
    }

    [Fact]
    public void State_reads_the_later_of_played_and_resumed()
    {
        var state = SnugshelfState.From(new UserItemState { LastPlayedAt = T0, LastResumedAt = T0.AddHours(1), Watched = true });

        Assert.Equal(T0.AddHours(1), state.LastPlayedAt);
        Assert.True(state.Watched);
    }

    [Theory]
    [InlineData(5, 2, 3)]
    [InlineData(2, 2, 0)]
    [InlineData(1, 3, 0)]
    [InlineData(0, 0, 0)]
    public void Offset_is_never_negative(int sourceCount, int events, int expected) =>
        Assert.Equal(expected, PlayOffsets.Compute(sourceCount, events));
}
