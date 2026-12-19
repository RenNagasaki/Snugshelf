using Snugshelf.Core.Entities;
using Snugshelf.Streaming.LiveTv.Schedule.Engine;
using static Snugshelf.Streaming.Tests.LiveTv.Sequencer.ScheduleHarness;

namespace Snugshelf.Streaming.Tests.LiveTv.Sequencer;

/// <summary>
/// Orders and positions (work package Scope "Engine" > Orders, Positions; decision on <c>RoundStartedAt</c>). Each test
/// uses a 30-minute block at 18:00 that plays one unit per day, followed by a filler block of 30-minute movies at 18:30.
/// </summary>
public class OrderTests
{
    private static readonly DateTimeOffset Start = Monday.AddHours(18);

    private static (ScheduleHarness Harness, EngineEntry Entry) Daily(IEnumerable<SourceItem> source, ScheduleOrder order,
        int? minRepeatDistance = null, long seed = 42, Guid? entryId = null)
    {
        var harness = new ScheduleHarness(Start, seed);
        var main = harness.Block(EveryDay, 18);
        var rest = harness.Block(EveryDay, 18, 30);
        var entry = harness.Entry(main, source, order, minRepeatDistance: minRepeatDistance, id: entryId);
        harness.Entry(rest, [Movie("Rest", 30)]);
        return (harness, entry);
    }

    private static List<Guid?> MainItems(ScheduleHarness harness, EngineEntry entry) =>
        [.. harness.Programs.Where(p => p.EntryId == entry.Id && p.Role == ProgramRole.Content).Select(p => p.ItemId)];

    [Fact]
    public void Chronological_one_per_occurrence_plays_E1_E2_E3_E1_E2_and_stores_round_1_index_2()
    {
        var show = NewId();
        SourceItem[] episodes = [Episode(show, 1, 1, "E1", 30), Episode(show, 1, 2, "E2", 30), Episode(show, 1, 3, "E3", 30)];
        var (harness, entry) = Daily(episodes, ScheduleOrder.Chronological);

        harness.Extend(Start.AddDays(4).AddMinutes(1));

        Assert.Equal([episodes[0].ItemId, episodes[1].ItemId, episodes[2].ItemId, episodes[0].ItemId, episodes[1].ItemId],
            MainItems(harness, entry));
        var position = harness.Positions[entry.Id];
        Assert.Equal((1, 2), (position.Round, position.Index));
        Assert.Equal(Start.AddDays(3), position.RoundStartedAt);
        Assert.Equal(SeededRandom.Mix(42, entry.Id, 1), position.RoundSeed);
        harness.AssertTimeline();
    }

    [Fact]
    public void Chronological_over_three_rounds_repeats_the_source_order_and_stores_each_round_start()
    {
        var show = NewId();
        SourceItem[] episodes = [Episode(show, 1, 1, "E1", 30), Episode(show, 1, 2, "E2", 30), Episode(show, 1, 3, "E3", 30)];
        var (harness, entry) = Daily(episodes, ScheduleOrder.Chronological);

        harness.Extend(Start.AddDays(8).AddMinutes(1));

        var ids = episodes.Select(e => (Guid?)e.ItemId).ToList();
        Assert.Equal([.. ids, .. ids, .. ids], MainItems(harness, entry));
        Assert.Equal(new EntryPosition(2, 3, SeededRandom.Mix(42, entry.Id, 2), Start.AddDays(6)), harness.Positions[entry.Id]);
    }

    [Fact]
    public void Shuffle_plays_every_item_once_per_round_in_the_seeded_order()
    {
        var show = NewId();
        SourceItem[] episodes =
        [
            Episode(show, 1, 1, "E1", 30, id: Guid.Parse("10000000-0000-0000-0000-000000000001")),
            Episode(show, 1, 2, "E2", 30, id: Guid.Parse("10000000-0000-0000-0000-000000000002")),
            Episode(show, 1, 3, "E3", 30, id: Guid.Parse("10000000-0000-0000-0000-000000000003")),
            Episode(show, 1, 4, "E4", 30, id: Guid.Parse("10000000-0000-0000-0000-000000000004")),
        ];
        var (harness, entry) = Daily(episodes, ScheduleOrder.Shuffle, entryId: Guid.Parse("20000000-0000-0000-0000-000000000001"));

        harness.Extend(Start.AddDays(11).AddMinutes(1));

        var played = MainItems(harness, entry);
        Assert.Equal(12, played.Count);
        // Golden values for seed 42 (computed once with SplitMix64): changing them changes every existing channel.
        Assert.Equal("E2 E3 E1 E4 E2 E4 E1 E3 E4 E3 E2 E1", string.Join(" ", played.Select(id => episodes.Single(e => e.ItemId == id).Title)));
        for (var round = 0; round < 3; round++)
        {
            var expected = SeededRandom.Permutation(SeededRandom.Mix(42, entry.Id, round), episodes.Select(e => e.ItemId));
            Assert.Equal(expected.Select(id => (Guid?)id), played.Skip(round * 4).Take(4));
            Assert.Equal(episodes.Select(e => (Guid?)e.ItemId).Order(), played.Skip(round * 4).Take(4).Order());
        }
    }

    [Fact]
    public void Random_never_repeats_within_the_distance_also_across_runs()
    {
        var movies = Enumerable.Range(1, 5).Select(i => Movie($"M{i}", 30)).ToArray();
        var (oneShot, entry) = Daily(movies, ScheduleOrder.Random, minRepeatDistance: 3);
        var stepwise = oneShot.Fresh();

        oneShot.Extend(Start.AddDays(29).AddMinutes(1));
        stepwise.ExtendStepwise(Start, Start.AddDays(29).AddMinutes(1), TimeSpan.FromHours(7), TimeSpan.FromHours(10));

        var picks = MainItems(oneShot, entry);
        Assert.Equal(30, picks.Count);
        for (var i = 0; i + 3 < picks.Count; i++)
            Assert.Equal(4, picks.Skip(i).Take(4).Distinct().Count());
        Assert.Equal(5, picks.Distinct().Count());
        AssertSamePrograms(oneShot.Programs, stepwise.Programs);
        Assert.Equal(oneShot.Positions[entry.Id], stepwise.Positions[entry.Id]);
    }

    [Fact]
    public void Random_with_distance_above_the_source_size_is_capped_at_size_minus_one()
    {
        SourceItem[] movies = [Movie("A", 30), Movie("B", 30)];
        var (harness, entry) = Daily(movies, ScheduleOrder.Random, minRepeatDistance: 5);

        harness.Extend(Start.AddDays(5).AddMinutes(1));

        var picks = MainItems(harness, entry);
        Assert.Equal(6, picks.Count);
        for (var i = 1; i < picks.Count; i++)
            Assert.NotEqual(picks[i - 1], picks[i]);
    }
}
