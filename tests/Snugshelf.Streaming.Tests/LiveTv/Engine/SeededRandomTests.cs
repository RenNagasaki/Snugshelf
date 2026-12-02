using Snugshelf.Streaming.LiveTv.Schedule.Engine;

namespace Snugshelf.Streaming.Tests.LiveTv.Engine;

/// <summary>
/// SplitMix64 with golden values: the reference sequence of seed 1234567 and literals computed once by an independent
/// implementation, so a change of the algorithm or of the Guid byte order breaks every stored schedule visibly.
/// </summary>
public class SeededRandomTests
{
    private static readonly Guid Sample = Guid.Parse("01234567-89ab-cdef-0123-456789abcdef");

    [Fact]
    public void Sequence_matches_the_splitmix64_reference()
    {
        var random = new SeededRandom(1234567);

        ulong[] actual = [random.NextUInt64(), random.NextUInt64(), random.NextUInt64(), random.NextUInt64(), random.NextUInt64()];

        Assert.Equal([6457827717110365317UL, 3203168211198807973UL, 9817491932198370423UL, 4593380528125082431UL, 16408922859458223821UL], actual);
    }

    [Fact]
    public void Seed_zero_is_a_valid_seed()
    {
        var random = new SeededRandom(0);

        Assert.Equal(16294208416658607535UL, random.NextUInt64());
        Assert.Equal(7960286522194355700UL, random.NextUInt64());
    }

    [Fact]
    public void Mix_gives_the_golden_values()
    {
        Assert.Equal(-4767286540954276203L, SeededRandom.Mix(42));
        Assert.Equal(-5478879032525324330L, SeededRandom.Mix(42, Sample));
        Assert.Equal(-7480407890208084910L, SeededRandom.Mix(Sample, 42));
        Assert.Equal(-879779150022717397L, SeededRandom.Mix(42, 7, 3));
        Assert.Equal(-2447048559937167164L, SeededRandom.Mix(-1));
    }

    [Fact]
    public void Mix_reads_a_guid_in_rfc_byte_order_on_every_platform()
    {
        Assert.Equal(SeededRandom.Mix(0x0123456789ABCDEF, 0x0123456789ABCDEF), SeededRandom.Mix(Sample));
        Assert.NotEqual(SeededRandom.Mix(Guid.Parse("00000000-0000-0000-0000-000000000001")),
            SeededRandom.Mix(Guid.Parse("01000000-0000-0000-0000-000000000000")));
    }

    [Fact]
    public void Mix_depends_on_the_order_of_its_parts()
    {
        Assert.NotEqual(SeededRandom.Mix(1, 2), SeededRandom.Mix(2, 1));
    }

    [Fact]
    public void NextBelow_gives_the_golden_values()
    {
        var ten = new SeededRandom(42);
        var three = new SeededRandom(7);

        int[] tens = [.. Enumerable.Range(0, 10).Select(_ => ten.NextBelow(10))];
        int[] threes = [.. Enumerable.Range(0, 8).Select(_ => three.NextBelow(3))];

        Assert.Equal([7, 1, 2, 3, 0, 8, 2, 8, 3, 6], tens);
        Assert.Equal([1, 0, 2, 1, 1, 0, 1, 0], threes);
    }

    [Fact]
    public void NextBelow_one_is_always_zero_and_stays_in_range_for_large_bounds()
    {
        var random = new SeededRandom(99);

        Assert.All(Enumerable.Range(0, 100), _ => Assert.Equal(0, random.NextBelow(1)));
        Assert.All(Enumerable.Range(0, 1000), _ => Assert.InRange(random.NextBelow(int.MaxValue), 0, int.MaxValue - 1));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-3)]
    public void NextBelow_rejects_an_empty_range(int n)
    {
        var random = new SeededRandom(1);

        Assert.Throws<ArgumentOutOfRangeException>(() => random.NextBelow(n));
    }

    [Fact]
    public void NextBelow_has_no_modulo_bias_over_many_draws()
    {
        var random = new SeededRandom(5);
        var counts = new int[3];

        for (var i = 0; i < 30_000; i++)
            counts[random.NextBelow(3)]++;

        Assert.All(counts, c => Assert.InRange(c, 9_700, 10_300));
    }

    [Fact]
    public void Permutation_orders_by_the_seeded_key()
    {
        var ids = Enumerable.Range(1, 5).Select(Id).ToList();

        var permutation = SeededRandom.Permutation(42, ids);

        Assert.Equal([Id(1), Id(3), Id(2), Id(5), Id(4)], permutation);
    }

    [Fact]
    public void Permutation_keeps_the_relative_order_when_a_key_is_added()
    {
        var before = SeededRandom.Permutation(42, Enumerable.Range(1, 5).Select(Id));

        var after = SeededRandom.Permutation(42, Enumerable.Range(1, 6).Select(Id));

        Assert.Equal(before, after.Where(id => id != Id(6)));
        Assert.Equal(6, after.Count);
    }

    [Fact]
    public void Permutation_of_items_uses_the_key_selector()
    {
        var items = Enumerable.Range(1, 5).Select(i => (Name: $"item{i}", Id: Id(i))).ToList();

        var permutation = SeededRandom.Permutation(42, items, i => i.Id);

        Assert.Equal(["item1", "item3", "item2", "item5", "item4"], permutation.Select(i => i.Name));
    }

    private static Guid Id(int value) => Guid.Parse($"00000000-0000-0000-0000-{value:D12}");
}
