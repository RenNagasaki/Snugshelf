using Snugshelf.Core.Entities;

namespace Snugshelf.Streaming.LiveTv.Schedule.Engine.Fillers;

/// <summary>A filler rule with the clips it may actually play (at least 1 s); null when none is left.</summary>
public sealed record ActiveRule(FillerRule Rule, IReadOnlyList<SourceItem> Clips)
{
    public const long MinClipMs = 1000;

    public static ActiveRule? Of(FillerRule? rule)
    {
        if (rule is null)
            return null;
        IReadOnlyList<SourceItem> clips = [.. rule.Clips.Where(c => c.RuntimeMs >= MinClipMs)];
        return clips.Count == 0 ? null : new ActiveRule(rule, clips);
    }
}

// Chronological strides by ClipCount (a 1024 stride restarts at clip 0 for every n dividing 1024). One break per group
// walks the list without gaps; extra picks (several mid-roll breaks, tail) overlap the next group's clips.
/// <summary>
/// Clip picks as a pure function of <c>(channel seed, preset id, role, group id, pick number)</c>: <c>Chronological</c>
/// takes clip <c>(GroupId * ClipCount + pick) mod n</c>; with walk index <c>GroupId * 1024 + pick</c>, <c>Shuffle</c>
/// takes position <c>walk mod n</c> of the seeded permutation of round <c>floor(walk / n)</c>, <c>Random</c> a seeded pick
/// per walk index.
/// </summary>
public sealed class ClipPicker(long channelSeed, long groupId)
{
    public const int PicksPerGroup = 1024;

    private readonly Dictionary<(Guid Preset, FillerRole Role, long Round), IReadOnlyList<SourceItem>> _permutations = [];

    public SourceItem Pick(ActiveRule active, int pickNumber)
    {
        ArgumentNullException.ThrowIfNull(active);
        var clips = active.Clips;
        var rule = active.Rule;
        long n = clips.Count;
        var walk = unchecked((groupId * PicksPerGroup) + pickNumber);
        var position = ((walk % n) + n) % n;
        switch (rule.Order)
        {
            case FillerOrder.Chronological:
                return clips[ChronologicalIndex(groupId, rule.ClipCount, pickNumber, n)];
            case FillerOrder.Shuffle:
                var round = (walk - position) / n;
                var key = (rule.PresetId, rule.Role, round);
                if (!_permutations.TryGetValue(key, out var permutation))
                {
                    permutation = SeededRandom.Permutation(
                        SeededRandom.Mix(channelSeed, rule.PresetId, (int)rule.Role, round), clips, c => c.ItemId);
                    _permutations[key] = permutation;
                }
                return permutation[(int)position];
            default:
                var random = new SeededRandom(SeededRandom.Mix(channelSeed, rule.PresetId, (int)rule.Role, walk));
                return clips[random.NextBelow(clips.Count)];
        }
    }

    private static int ChronologicalIndex(long groupId, int clipCount, int pickNumber, long n)
    {
        var group = ((groupId % n) + n) % n;
        var stride = Math.Max(1, clipCount) % n;
        var pick = ((pickNumber % n) + n) % n;
        return (int)((((group * stride) % n) + pick) % n);
    }
}
