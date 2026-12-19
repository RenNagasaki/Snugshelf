using Snugshelf.Metadata.Images;

namespace Snugshelf.Metadata.Tests;

/// <summary>The byte-bounded cache of the TMDB image pass-through (D149).</summary>
public sealed class TmdbImageCacheTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 9, 12, 0, 0, TimeSpan.Zero);

    private static CandidatePoster Entry(int bytes, TimeSpan validFor) => new(new byte[bytes], "image/jpeg", Now + validFor);

    [Fact]
    public void An_entry_above_the_entry_limit_is_not_kept()
    {
        var cache = new TmdbImageCache(100, 40);

        cache.Add("w1280/big.jpg", Entry(41, TimeSpan.FromMinutes(10)), Now);
        cache.Add("w185/fits.jpg", Entry(40, TimeSpan.FromMinutes(10)), Now);

        Assert.Null(cache.Get("w1280/big.jpg", Now));
        Assert.Equal(40, cache.Get("w185/fits.jpg", Now)!.Bytes.Length);
        Assert.Equal(40, cache.Bytes);
    }

    [Fact]
    public void Overflow_drops_expired_entries_first_and_keeps_fresh_ones()
    {
        var cache = new TmdbImageCache(100, 50);
        cache.Add("old", Entry(40, TimeSpan.FromMinutes(1)), Now);
        cache.Add("fresh", Entry(30, TimeSpan.FromMinutes(10)), Now);
        var later = Now + TimeSpan.FromMinutes(5);

        cache.Add("new", Entry(40, TimeSpan.FromMinutes(10)), later);

        Assert.Null(cache.Get("old", later));
        Assert.NotNull(cache.Get("fresh", later));
        Assert.NotNull(cache.Get("new", later));
        Assert.Equal(70, cache.Bytes);
    }

    [Fact]
    public void Overflow_without_expired_entries_clears_the_cache()
    {
        var cache = new TmdbImageCache(100, 50);
        cache.Add("a", Entry(50, TimeSpan.FromMinutes(10)), Now);
        cache.Add("b", Entry(40, TimeSpan.FromMinutes(10)), Now);

        cache.Add("c", Entry(20, TimeSpan.FromMinutes(10)), Now);

        Assert.Equal((1, 20L), (cache.Count, cache.Bytes));
        Assert.NotNull(cache.Get("c", Now));
    }

    [Fact]
    public void Replacing_a_key_and_reading_an_expired_entry_keep_the_byte_count_right()
    {
        var cache = new TmdbImageCache(100, 50);
        cache.Add("a", Entry(50, TimeSpan.FromMinutes(1)), Now);
        cache.Add("a", Entry(30, TimeSpan.FromMinutes(1)), Now);
        Assert.Equal(30, cache.Bytes);

        Assert.Null(cache.Get("a", Now + TimeSpan.FromMinutes(1)));

        Assert.Equal((0, 0L), (cache.Count, cache.Bytes));
    }

    [Fact]
    public void Parallel_adds_never_cross_the_bound()
    {
        var cache = new TmdbImageCache(1000, 100);

        Parallel.For(0, 500, new ParallelOptions { MaxDegreeOfParallelism = 4 }, i => cache.Add($"k{i}", Entry(30 + i % 70, TimeSpan.FromMinutes(10)), Now));

        Assert.InRange(cache.Bytes, 1, 1000);
        Assert.Equal(cache.Bytes, Enumerable.Range(0, 500).Select(i => cache.Get($"k{i}", Now)?.Bytes.LongLength ?? 0).Sum());
    }
}
