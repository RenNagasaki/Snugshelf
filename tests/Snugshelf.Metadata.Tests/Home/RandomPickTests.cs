using Snugshelf.Metadata.Home;

namespace Snugshelf.Metadata.Tests.Home;

/// <summary>
/// Seeded ranking of the random home carousel (D152). The literal lists come from an independent implementation of the
/// D152 formula (SplitMix64 finalizer, GUID bytes as in <see cref="Guid.ToByteArray()"/>, two little-endian halves).
/// </summary>
public sealed class RandomPickTests
{
    private static Guid Id(int n) => Guid.Parse($"0193a1b2-0000-7000-8000-{n:x12}");

    private static Guid[] Ids(params int[] numbers) => [.. numbers.Select(Id)];

    private static readonly Guid[] Twelve = Ids(1, 2, 3, 4, 5, 6, 7, 8, 9, 10, 11, 12);

    [Fact]
    public void Golden_vector_for_seed_42()
    {
        Assert.Equal(Ids(0x09, 0x02, 0x0a, 0x05, 0x0b), RandomPick.Take(Twelve, 5, 42));
        Assert.Equal(Ids(0x09, 0x02, 0x0a, 0x05, 0x0b, 0x06, 0x08, 0x04, 0x01, 0x0c, 0x03, 0x07), RandomPick.Take(Twelve, 12, 42));
    }

    [Fact]
    public void Seed_and_minus_seed_rank_differently()
    {
        Assert.Equal(Ids(0x0a, 0x01, 0x05, 0x04, 0x03, 0x08, 0x06, 0x09, 0x07, 0x0c, 0x0b, 0x02), RandomPick.Take(Twelve, 12, 7));
        Assert.Equal(Ids(0x0c, 0x09, 0x01, 0x02, 0x06, 0x0b, 0x05, 0x0a, 0x04, 0x07, 0x03, 0x08), RandomPick.Take(Twelve, 12, -7));
    }

    [Theory]
    [InlineData(12, 5, 5)]
    [InlineData(3, 5, 3)]
    [InlineData(5, 5, 5)]
    [InlineData(12, 0, 0)]
    public void Takes_min_of_count_and_candidates(int candidates, int count, int expected)
    {
        var ids = Twelve[..candidates];

        var picked = RandomPick.Take(ids, count, 42);

        Assert.Equal(expected, picked.Count);
        Assert.All(picked, id => Assert.Contains(id, ids));
    }

    [Fact]
    public void Duplicates_count_once()
    {
        var picked = RandomPick.Take([.. Twelve, .. Twelve[..6]], 12, 42);

        Assert.Equal(RandomPick.Take(Twelve, 12, 42), picked);
    }

    [Fact]
    public void Input_order_does_not_matter()
    {
        Assert.Equal(RandomPick.Take(Twelve, 5, 42), RandomPick.Take([.. Twelve.Reverse()], 5, 42));
    }

    [Fact]
    public void Empty_input_gives_an_empty_selection()
    {
        Assert.Empty(RandomPick.Take([], 5, 42));
    }

    [Fact]
    public void A_new_candidate_that_ranks_high_replaces_only_the_last_slot()
    {
        Assert.Equal(Ids(0x09, 0x02, 0x0a, 0x1e, 0x05), RandomPick.Take([.. Twelve, Id(0x1e)], 5, 42));
    }

    [Fact]
    public void A_new_candidate_that_ranks_low_changes_nothing()
    {
        Assert.Equal(Ids(0x09, 0x02, 0x0a, 0x05, 0x0b), RandomPick.Take([.. Twelve, Id(0x0d)], 5, 42));
    }

    [Fact]
    public void Removing_a_selected_candidate_brings_in_exactly_the_next_ranked_one()
    {
        Assert.Equal(Ids(0x09, 0x02, 0x05, 0x0b, 0x06), RandomPick.Take([.. Twelve.Where(id => id != Id(0x0a))], 5, 42));
    }

    [Fact]
    public void A_negative_count_is_rejected()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => RandomPick.Take(Twelve, -1, 42));
    }
}
