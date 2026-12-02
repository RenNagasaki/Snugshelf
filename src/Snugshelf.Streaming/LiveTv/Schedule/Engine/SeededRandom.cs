using System.Buffers.Binary;

namespace Snugshelf.Streaming.LiveTv.Schedule.Engine;

/// <summary>
/// The only random source of the schedule (SplitMix64): the same seed gives the same numbers in every process and
/// runtime. Never use <see cref="Random"/>, <see cref="HashCode"/> or <c>GetHashCode</c> for schedule choices.
/// </summary>
public sealed class SeededRandom(long seed)
{
    private const ulong Golden = 0x9E3779B97F4A7C15UL;

    private ulong _state = unchecked((ulong)seed);

    public ulong NextUInt64()
    {
        _state = unchecked(_state + Golden);
        return Finalize(_state);
    }

    /// <summary>Uniform in <c>[0, n)</c> without modulo bias (Lemire's multiply-shift with rejection).</summary>
    public int NextBelow(int n)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(n);
        var bound = (ulong)n;
        var product = (UInt128)NextUInt64() * bound;
        var low = (ulong)product;
        if (low < bound)
        {
            var threshold = unchecked(0UL - bound) % bound;
            while (low < threshold)
            {
                product = (UInt128)NextUInt64() * bound;
                low = (ulong)product;
            }
        }
        return (int)(product >> 64);
    }

    /// <summary>A stable 64-bit key of <paramref name="parts"/>; order matters. A <see cref="Guid"/> counts in RFC 4122 byte order.</summary>
    public static long Mix(params ReadOnlySpan<MixPart> parts)
    {
        var state = 0UL;
        foreach (var part in parts)
        {
            state = Step(state, part.High);
            if (part.IsGuid)
                state = Step(state, part.Low);
        }
        return unchecked((long)state);
    }

    /// <summary>
    /// <paramref name="keys"/> ordered by <c>Mix(seed, key)</c> (ties by the key), so the relative order of two keys never
    /// depends on the other keys: adding an item keeps the order of the existing ones.
    /// </summary>
    public static IReadOnlyList<Guid> Permutation(long seed, IEnumerable<Guid> keys) => Permutation(seed, keys, k => k);

    public static IReadOnlyList<T> Permutation<T>(long seed, IEnumerable<T> items, Func<T, Guid> key)
    {
        ArgumentNullException.ThrowIfNull(items);
        ArgumentNullException.ThrowIfNull(key);
        return [.. items.Select(i => (Item: i, Key: key(i)))
            .OrderBy(x => Mix(seed, x.Key)).ThenBy(x => x.Key)
            .Select(x => x.Item)];
    }

    private static ulong Step(ulong state, ulong word) => Finalize(unchecked(state + Golden) ^ word);

    private static ulong Finalize(ulong z)
    {
        unchecked
        {
            z = (z ^ (z >> 30)) * 0xBF58476D1CE4E5B9UL;
            z = (z ^ (z >> 27)) * 0x94D049BB133111EBUL;
            return z ^ (z >> 31);
        }
    }
}

/// <summary>One part of <see cref="SeededRandom.Mix"/>: a number or a <see cref="Guid"/> (two words, RFC 4122 byte order).</summary>
public readonly struct MixPart
{
    private MixPart(ulong high, ulong low, bool isGuid)
    {
        High = high;
        Low = low;
        IsGuid = isGuid;
    }

    internal ulong High { get; }

    internal ulong Low { get; }

    internal bool IsGuid { get; }

    public static implicit operator MixPart(long value) => FromInt64(value);

    public static implicit operator MixPart(Guid value) => FromGuid(value);

    public static MixPart FromInt64(long value) => new(unchecked((ulong)value), 0, false);

    public static MixPart FromGuid(Guid value)
    {
        Span<byte> bytes = stackalloc byte[16];
        value.TryWriteBytes(bytes, bigEndian: true, out _);
        return new(BinaryPrimitives.ReadUInt64BigEndian(bytes), BinaryPrimitives.ReadUInt64BigEndian(bytes[8..]), true);
    }
}
