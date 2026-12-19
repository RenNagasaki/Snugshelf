using Microsoft.Extensions.Time.Testing;
using Snugshelf.Integrations.YouTube;

namespace Snugshelf.Integrations.Tests.YouTube;

/// <summary>The bounded memory cache of the live YouTube data (D164 (3)): age limit per read and least-recently-used eviction.</summary>
public sealed class YouTubeCacheTests
{
    private static readonly DateTimeOffset Start = new(2026, 12, 16, 12, 0, 0, TimeSpan.Zero);

    [Fact]
    public void An_entry_is_returned_until_it_is_as_old_as_the_reader_allows()
    {
        var time = new FakeTimeProvider(Start);
        var cache = new YouTubeCache<string, int>(10, time);
        cache.Set("a", 1);

        time.Advance(TimeSpan.FromMinutes(10) - TimeSpan.FromTicks(1));
        var fresh = cache.TryGet("a", TimeSpan.FromMinutes(10), out var value);
        time.Advance(TimeSpan.FromTicks(1));
        var stale = cache.TryGet("a", TimeSpan.FromMinutes(10), out _);
        var anyAge = cache.TryGet("a", TimeSpan.MaxValue, out var kept, out var storedAt);

        Assert.Equal((true, 1, false, true, 1, Start), (fresh, value, stale, anyAge, kept, storedAt));
    }

    [Fact]
    public void The_least_recently_read_entry_goes_at_capacity()
    {
        var cache = new YouTubeCache<string, int>(2, new FakeTimeProvider(Start));
        cache.Set("a", 1);
        cache.Set("b", 2);
        cache.TryGet("a", TimeSpan.MaxValue, out _);

        cache.Set("c", 3);

        Assert.Equal((2, true, false, true), (cache.Count, cache.TryGet("a", TimeSpan.MaxValue, out _), cache.TryGet("b", TimeSpan.MaxValue, out _),
            cache.TryGet("c", TimeSpan.MaxValue, out _)));
    }

    [Fact]
    public void Touch_restarts_the_age_and_remove_where_drops_matching_keys()
    {
        var time = new FakeTimeProvider(Start);
        var cache = new YouTubeCache<(int User, string Id), int>(10, time);
        cache.Set((1, "x"), 1);
        cache.Set((2, "x"), 2);
        time.Advance(TimeSpan.FromMinutes(20));

        cache.Touch((1, "x"));
        cache.RemoveWhere(k => k.User == 2);

        Assert.Equal((true, 1), (cache.TryGet((1, "x"), TimeSpan.FromMinutes(1), out _), cache.Count));
    }
}
