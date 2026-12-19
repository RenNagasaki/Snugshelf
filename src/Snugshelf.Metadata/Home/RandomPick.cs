using System.Buffers.Binary;

namespace Snugshelf.Metadata.Home;

/// <summary>
/// Seeded selection of the random home carousel (D152): every id gets a fixed 64-bit key from the seed and its bytes,
/// the lowest keys win, ties by <see cref="Guid.CompareTo(Guid)"/>. Because each key depends only on its own id, adding a
/// candidate changes the selection by at most one id, and removing a selected one moves in exactly the next-ranked id.
/// </summary>
public static class RandomPick
{
    /// <summary>The first <paramref name="count"/> ids of <paramref name="ids"/> in seeded rank order, duplicates once.</summary>
    public static IReadOnlyList<Guid> Take(IReadOnlyCollection<Guid> ids, int count, int seed)
    {
        ArgumentNullException.ThrowIfNull(ids);
        ArgumentOutOfRangeException.ThrowIfNegative(count);
        if (count == 0)
            return [];
        var start = Mix((uint)seed);
        var best = new List<(ulong Rank, Guid Id)>(count + 1);
        foreach (var id in ids)
        {
            var entry = (Rank: Key(start, id), Id: id);
            if (best.Count == count && Compare(entry, best[^1]) >= 0)
                continue;
            var at = best.FindIndex(e => Compare(entry, e) <= 0);
            if (at >= 0 && best[at] == entry)
                continue;
            best.Insert(at < 0 ? best.Count : at, entry);
            if (best.Count > count)
                best.RemoveAt(count);
        }
        return [.. best.Select(e => e.Id)];
    }

    private static int Compare((ulong Rank, Guid Id) a, (ulong Rank, Guid Id) b)
    {
        var byRank = a.Rank.CompareTo(b.Rank);
        return byRank != 0 ? byRank : a.Id.CompareTo(b.Id);
    }

    private static ulong Key(ulong start, Guid id)
    {
        Span<byte> bytes = stackalloc byte[16];
        id.TryWriteBytes(bytes);
        var lo = BinaryPrimitives.ReadUInt64LittleEndian(bytes);
        var hi = BinaryPrimitives.ReadUInt64LittleEndian(bytes[8..]);
        return Mix(Mix(start ^ lo) ^ hi);
    }

    /// <summary>The SplitMix64 finalizer (constants fixed in D152).</summary>
    private static ulong Mix(ulong z)
    {
        z = (z ^ (z >> 30)) * 0xBF58476D1CE4E5B9UL;
        z = (z ^ (z >> 27)) * 0x94D049BB133111EBUL;
        return z ^ (z >> 31);
    }
}
