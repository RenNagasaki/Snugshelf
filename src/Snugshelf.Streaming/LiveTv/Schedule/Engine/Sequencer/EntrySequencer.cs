using Snugshelf.Core.Entities;

namespace Snugshelf.Streaming.LiveTv.Schedule.Engine.Sequencer;

/// <summary>
/// The content side of one entry: units of its eligible source items and the next unit for a position. A
/// <c>Chronological</c> or <c>Shuffle</c> round holds the units whose items have <c>CreatedAt &lt;= RoundStartedAt</c>;
/// <c>Shuffle</c> orders them by <c>Mix(RoundSeed, first item id)</c>; <c>Random</c> draws per index from every unit except
/// the last <c>MinRepeatDistance</c> picks. Pure: <see cref="Next"/> never changes state.
/// </summary>
internal sealed class EntrySequencer
{
    private readonly long _channelSeed;

    private readonly IReadOnlyList<SourceItem> _items;

    private readonly bool _keepTogether;

    private readonly Dictionary<(long Seed, DateTimeOffset StartedAt), IReadOnlyList<ContentUnit>> _rounds = [];

    private Dictionary<Guid, ContentUnit>? _unitByItem;

    public EntrySequencer(long channelSeed, EngineEntry entry, IReadOnlyList<SourceItem> items)
    {
        ArgumentNullException.ThrowIfNull(entry);
        ArgumentNullException.ThrowIfNull(items);
        Entry = entry;
        _channelSeed = channelSeed;
        _keepTogether = entry.KeepMultiPartTogether && entry.SourceKind is ScheduleSourceKind.Season or ScheduleSourceKind.Show;
        _items = items;
        AllUnits = MultiPartUnits.Group(items, _keepTogether);
    }

    public EngineEntry Entry { get; }

    public IReadOnlyList<ContentUnit> AllUnits { get; }

    public bool IsEmpty => AllUnits.Count == 0;

    public long RoundSeed(int round) => SeededRandom.Mix(_channelSeed, Entry.Id, round);

    /// <summary>
    /// The next unit after <paramref name="position"/> (null = the entry never played), or null when no unit is available.
    /// A new round starts when the current one is used up; it begins at <paramref name="roundStart"/>.
    /// </summary>
    public SequencerPick? Next(EntryPosition? position, IReadOnlyList<Guid> recent, DateTimeOffset roundStart)
    {
        ArgumentNullException.ThrowIfNull(recent);
        if (IsEmpty)
            return null;
        var newRound = position is null;
        var round = position?.Round ?? 0;
        var index = position?.Index ?? 0;
        var seed = position?.RoundSeed ?? RoundSeed(0);
        var startedAt = position?.RoundStartedAt ?? roundStart;
        var units = RoundUnits(seed, startedAt);
        if (index >= units.Count)
        {
            round++;
            index = 0;
            seed = RoundSeed(round);
            startedAt = roundStart;
            newRound = true;
            units = RoundUnits(seed, startedAt);
        }
        if (units.Count == 0)
            return null;
        var unit = Entry.Order == ScheduleOrder.Random ? PickRandom(units, seed, index, recent) : units[index];
        return new SequencerPick(unit, new EntryPosition(round, index + 1, seed, startedAt), newRound);
    }

    /// <summary>
    /// <paramref name="position"/> moved back by <paramref name="units"/>; crossing into round r-1 keeps round r's
    /// <c>RoundStartedAt</c> (the earlier value is not stored) and uses the current source size.
    /// </summary>
    public EntryPosition Rewind(EntryPosition position, int units)
    {
        ArgumentNullException.ThrowIfNull(position);
        var round = position.Round;
        var index = position.Index - units;
        var seed = position.RoundSeed;
        while (index < 0 && round > 0)
        {
            round--;
            seed = RoundSeed(round);
            var size = RoundUnits(seed, position.RoundStartedAt).Count;
            if (size == 0)
            {
                index = 0;
                break;
            }
            index += size;
        }
        return new EntryPosition(round, Math.Max(index, 0), seed, position.RoundStartedAt);
    }

    /// <summary>The unit holding <paramref name="itemId"/> in the round of <paramref name="position"/>, else in the whole source.</summary>
    public (ContentUnit Unit, int Part)? UnitOf(Guid itemId, EntryPosition? position)
    {
        if (position is not null)
        {
            foreach (var unit in RoundUnits(position.RoundSeed, position.RoundStartedAt))
            {
                var part = IndexOf(unit, itemId);
                if (part >= 0)
                    return (unit, part);
            }
        }
        if (UnitByItem.TryGetValue(itemId, out var any))
            return (any, IndexOf(any, itemId));
        return null;
    }

    /// <summary>Whether <paramref name="itemId"/> starts a unit of the whole source; an unknown item counts as a start.</summary>
    public bool StartsUnit(Guid itemId) => !UnitByItem.TryGetValue(itemId, out var unit) || unit.Key == itemId;

    private Dictionary<Guid, ContentUnit> UnitByItem =>
        _unitByItem ??= AllUnits.SelectMany(u => u.Items.Select(i => (i.ItemId, Unit: u)))
            .GroupBy(x => x.ItemId).ToDictionary(g => g.Key, g => g.First().Unit);

    private IReadOnlyList<ContentUnit> RoundUnits(long seed, DateTimeOffset startedAt)
    {
        if (Entry.Order == ScheduleOrder.Random)
            return AllUnits;
        if (_rounds.TryGetValue((seed, startedAt), out var cached))
            return cached;
        var members = MultiPartUnits.Group([.. _items.Where(i => i.CreatedAt <= startedAt)], _keepTogether);
        IReadOnlyList<ContentUnit> units = Entry.Order == ScheduleOrder.Shuffle
            ? SeededRandom.Permutation(seed, members, u => u.Key)
            : members;
        _rounds[(seed, startedAt)] = units;
        return units;
    }

    private ContentUnit PickRandom(IReadOnlyList<ContentUnit> units, long seed, int index, IReadOnlyList<Guid> recent)
    {
        var distance = Math.Min(Entry.MinRepeatDistance ?? 0, units.Count - 1);
        var excluded = new HashSet<Guid>();
        for (var i = recent.Count - 1; i >= 0 && excluded.Count < distance; i--)
        {
            if (UnitByItem.TryGetValue(recent[i], out var unit))
                excluded.Add(unit.Key);
        }
        var candidates = units.Where(u => !excluded.Contains(u.Key)).ToList();
        var random = new SeededRandom(SeededRandom.Mix(seed, index));
        return candidates[random.NextBelow(candidates.Count)];
    }

    private static int IndexOf(ContentUnit unit, Guid itemId)
    {
        for (var i = 0; i < unit.Items.Count; i++)
        {
            if (unit.Items[i].ItemId == itemId)
                return i;
        }
        return -1;
    }
}
