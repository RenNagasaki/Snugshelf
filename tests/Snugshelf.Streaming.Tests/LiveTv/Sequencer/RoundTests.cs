using Snugshelf.Core.Entities;
using Snugshelf.Streaming.LiveTv.Schedule.Engine;
using static Snugshelf.Streaming.Tests.LiveTv.Sequencer.ScheduleHarness;

namespace Snugshelf.Streaming.Tests.LiveTv.Sequencer;

/// <summary>
/// Round membership by <c>RoundStartedAt</c>, removed items and the rewind for <c>RebuildFrom</c> (work package decision
/// on <c>RoundStartedAt</c>: an added item joins the next round; a removed one skips; a rewind across a round boundary
/// keeps round r's start, documented outcome). One unit plays per day at 18:00 (UTC), 30-minute movies follow at 18:30.
/// </summary>
public class RoundTests
{
    private static readonly DateTimeOffset Start = Monday.AddHours(18);

    private static readonly Guid Show = NewId();

    private static (ScheduleHarness Harness, EngineEntry Entry) Daily(IEnumerable<SourceItem> source, ScheduleOrder order)
    {
        var harness = new ScheduleHarness(Start);
        var main = harness.Block(EveryDay, 18);
        var rest = harness.Block(EveryDay, 18, 30);
        var entry = harness.Entry(main, source, order, kind: ScheduleSourceKind.Season);
        harness.Entry(rest, [Movie("Rest", 30)]);
        return (harness, entry);
    }

    private static List<string> Played(ScheduleHarness harness, EngineEntry entry) =>
        [.. harness.Programs.Where(p => p.EntryId == entry.Id && p.Role == ProgramRole.Content).Select(p => p.Title)];

    private static SourceItem E(int number, DateTimeOffset? createdAt = null) => Episode(Show, 1, number, $"E{number}", 30, createdAt);

    [Fact]
    public void An_item_added_during_a_round_plays_from_the_next_round_on_without_a_repeat()
    {
        var tuesdayNoon = Monday.AddDays(1).AddHours(12);
        var (oneShot, entry) = Daily([E(0, tuesdayNoon), E(1), E(2), E(3)], ScheduleOrder.Chronological);
        var daily = oneShot.Fresh();

        oneShot.Extend(Start.AddDays(6).AddMinutes(1));
        daily.ExtendStepwise(Start, Start.AddDays(6).AddMinutes(1), TimeSpan.FromDays(1), TimeSpan.FromHours(30));

        Assert.Equal(["E1", "E2", "E3", "E0", "E1", "E2", "E3"], Played(oneShot, entry));
        Assert.Equal(new EntryPosition(1, 4, SeededRandom.Mix(42, entry.Id, 1), Start.AddDays(3)), oneShot.Positions[entry.Id]);
        AssertSamePrograms(oneShot.Programs, daily.Programs);
    }

    [Fact]
    public void A_shuffle_round_keeps_its_order_when_an_item_is_added_and_the_next_round_holds_it()
    {
        var tuesdayNoon = Monday.AddDays(1).AddHours(12);
        SourceItem[] old = [E(1), E(2), E(3)];
        var added = E(4, tuesdayNoon);
        var (with, entry) = Daily([.. old, added], ScheduleOrder.Shuffle);
        var without = with.Fresh();
        without.RemoveFromSources(added);

        with.Extend(Start.AddDays(6).AddMinutes(1));
        without.Extend(Start.AddDays(2).AddMinutes(1));

        var played = Played(with, entry);
        Assert.Equal(Played(without, entry), played.Take(3));
        Assert.Equal(["E1", "E2", "E3", "E4"], played.Skip(3).Order());
        var roundOne = SeededRandom.Permutation(SeededRandom.Mix(42, entry.Id, 1), [.. old.Select(e => e.ItemId), added.ItemId]);
        Assert.Equal(roundOne.Select(id => id == added.ItemId ? "E4" : old.Single(e => e.ItemId == id).Title), played.Skip(3));
    }

    [Fact]
    public void A_removed_item_before_the_position_skips_one_item_cleanly()
    {
        var first = E(1);
        var (harness, entry) = Daily([first, E(2), E(3), E(4)], ScheduleOrder.Chronological);
        harness.Extend(Start.AddDays(1).AddMinutes(1));

        harness.RemoveFromSources(first);
        harness.Extend(Start.AddDays(4).AddMinutes(1));

        Assert.Equal(["E1", "E2", "E4", "E2", "E3"], Played(harness, entry));
        Assert.Equal((1, 2), (harness.Positions[entry.Id].Round, harness.Positions[entry.Id].Index));
        harness.AssertTimeline();
    }

    [Fact]
    public void A_rewind_across_a_round_boundary_restores_the_previous_round_with_the_later_round_start()
    {
        var tuesdayNoon = Monday.AddDays(1).AddHours(12);
        var (harness, entry) = Daily([E(1), E(2), E(3), E(4, tuesdayNoon)], ScheduleOrder.Chronological);
        harness.Extend(Start.AddDays(3).AddMinutes(1));
        Assert.Equal(["E1", "E2", "E3", "E1"], Played(harness, entry));

        harness.RebuildFrom(Start.AddDays(2).AddHours(-1), Start.AddDays(3).AddMinutes(1));

        // Documented outcome: E4 (created between the two round starts) plays once in the rewound round 0, E3 is skipped.
        Assert.Equal(["E1", "E2", "E4", "E1"], Played(harness, entry));
        Assert.Equal(new EntryPosition(1, 1, SeededRandom.Mix(42, entry.Id, 1), Start.AddDays(3)), harness.Positions[entry.Id]);
        harness.AssertTimeline();
    }

    [Fact]
    public void A_shuffle_rewind_across_a_round_boundary_uses_the_round_0_permutation_of_the_later_membership()
    {
        var tuesdayNoon = Monday.AddDays(1).AddHours(12);
        SourceItem[] episodes = [E(1), E(2), E(3), E(4, tuesdayNoon)];
        var (harness, entry) = Daily(episodes, ScheduleOrder.Shuffle);
        harness.Extend(Start.AddDays(3).AddMinutes(1));
        var before = Played(harness, entry);

        harness.RebuildFrom(Start.AddDays(2).AddHours(-1), Start.AddDays(3).AddMinutes(1));

        string Title(Guid id) => episodes.Single(e => e.ItemId == id).Title;
        var roundZeroLater = SeededRandom.Permutation(SeededRandom.Mix(42, entry.Id, 0), episodes.Select(e => e.ItemId));
        var roundOne = SeededRandom.Permutation(SeededRandom.Mix(42, entry.Id, 1), episodes.Select(e => e.ItemId));
        Assert.Equal([before[0], before[1], Title(roundZeroLater[3]), Title(roundOne[0])], Played(harness, entry));
        Assert.Equal(before[3], Title(roundOne[0]));
    }

    [Fact]
    public void Rewind_stops_at_the_first_round_start()
    {
        var (harness, entry) = Daily([E(1), E(2)], ScheduleOrder.Chronological);
        harness.Extend(Start.AddDays(2).AddMinutes(1));
        var input = harness.Input(Start.AddDays(3), harness.Positions);

        var rewound = ScheduleEngine.Rewind(input, new Dictionary<Guid, int> { [entry.Id] = 10 });

        Assert.Equal((0, 0), (rewound[entry.Id].Round, rewound[entry.Id].Index));
        Assert.Equal(SeededRandom.Mix(42, entry.Id, 0), rewound[entry.Id].RoundSeed);
    }

    [Fact]
    public void Lost_units_count_a_multi_part_unit_once_and_not_when_its_first_part_is_kept()
    {
        var (harness, entry) = Daily([E(1), Episode(Show, 1, 2, "Two (1)", 30), Episode(Show, 1, 3, "Two (2)", 30)], ScheduleOrder.Chronological);
        harness.Entries[0] = entry with { KeepMultiPartTogether = true };
        var keep = harness.Entries[0];
        var input = harness.Input(Start, harness.Positions);
        EngineProgram Content(SourceItem item, long groupId, long inMs = 0) =>
            new(Start, Start.AddMinutes(1), item.ItemId, item.VersionId, inMs, inMs + 60_000, ProgramRole.Content, keep.Id, groupId, item.Title);
        var source = harness.Sources[keep.Id];

        var bothParts = ScheduleEngine.LostUnits(input, [Content(source[1], 5), Content(source[2], 6), Content(source[0], 7)]);
        var secondPartOnly = ScheduleEngine.LostUnits(input, [Content(source[2], 6), Content(source[0], 7, inMs: 60_000)]);

        Assert.Equal(2, bothParts[keep.Id]);
        Assert.False(secondPartOnly.ContainsKey(keep.Id));
    }
}
