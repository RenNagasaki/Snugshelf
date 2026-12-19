using Microsoft.Extensions.Time.Testing;
using Snugshelf.Server.Auth;

namespace Snugshelf.Server.Tests;

/// <summary>
/// <see cref="ApiKeyCache"/> (D138 decision 3): only entries read from the DB, at most 10,000, no insert when full,
/// every entry expires after 5 minutes.
/// </summary>
public sealed class ApiKeyCacheTests
{
    private static readonly DateTimeOffset Start = new(2026, 12, 3, 12, 0, 0, TimeSpan.Zero);

    private static ApiKeyCacheEntry Entry(int n) =>
        new(Guid.CreateVersion7(), Guid.CreateVersion7(), Guid.CreateVersion7(), Start.AddMinutes(-n), n, Deleted: false);

    private static string Hash(int n) => n.ToString("x64", System.Globalization.CultureInfo.InvariantCulture);

    [Fact]
    public void An_unknown_hash_is_a_miss_and_leaves_no_entry()
    {
        var cache = new ApiKeyCache(new FakeTimeProvider(Start));

        Assert.False(cache.TryGet(Hash(1), out _));
        Assert.False(cache.TryGet(Hash(1), out _));
        Assert.Equal(0, cache.Count);
    }

    [Fact]
    public void An_added_entry_is_returned_until_five_minutes_pass()
    {
        var clock = new FakeTimeProvider(Start);
        var cache = new ApiKeyCache(clock);
        var entry = Entry(1);
        Assert.True(cache.Add(Hash(1), entry));

        clock.Advance(ApiKeyCache.MaxAge - TimeSpan.FromTicks(1));
        Assert.True(cache.TryGet(Hash(1), out var before));
        clock.Advance(TimeSpan.FromTicks(1));
        var hit = cache.TryGet(Hash(1), out _);

        Assert.Equal(entry, before);
        Assert.False(hit);
        Assert.Equal(0, cache.Count);
    }

    [Fact]
    public void A_full_cache_takes_no_new_entry_but_replaces_an_existing_one()
    {
        var clock = new FakeTimeProvider(Start);
        var cache = new ApiKeyCache(clock);
        for (var n = 0; n < ApiKeyCache.MaxEntries; n++)
            Assert.True(cache.Add(Hash(n), Entry(n)));
        var replacement = Entry(7) with { Deleted = true };

        var added = cache.Add(Hash(ApiKeyCache.MaxEntries), Entry(ApiKeyCache.MaxEntries));
        var replaced = cache.Add(Hash(7), replacement);

        Assert.False(added);
        Assert.False(cache.TryGet(Hash(ApiKeyCache.MaxEntries), out _));
        Assert.True(replaced);
        Assert.True(cache.TryGet(Hash(7), out var seven));
        Assert.Equal(replacement, seven);
        Assert.Equal(ApiKeyCache.MaxEntries, cache.Count);
    }

    [Fact]
    public void A_full_cache_drops_expired_entries_before_it_refuses()
    {
        var clock = new FakeTimeProvider(Start);
        var cache = new ApiKeyCache(clock);
        for (var n = 0; n < ApiKeyCache.MaxEntries - 1; n++)
            cache.Add(Hash(n), Entry(n));
        clock.Advance(ApiKeyCache.MaxAge);
        cache.Add(Hash(ApiKeyCache.MaxEntries - 1), Entry(ApiKeyCache.MaxEntries - 1));

        var added = cache.Add(Hash(ApiKeyCache.MaxEntries), Entry(ApiKeyCache.MaxEntries));

        Assert.True(added);
        Assert.Equal(2, cache.Count);
        Assert.True(cache.TryGet(Hash(ApiKeyCache.MaxEntries), out _));
    }

    [Fact]
    public void Remove_drops_the_entry()
    {
        var cache = new ApiKeyCache(new FakeTimeProvider(Start));
        cache.Add(Hash(1), Entry(1));
        cache.Add(Hash(2), Entry(2));

        cache.Remove(Hash(1));

        Assert.False(cache.TryGet(Hash(1), out _));
        Assert.True(cache.TryGet(Hash(2), out _));
    }
}
