using Snugshelf.IntegrationTests.Playback.Transcode;
using Xunit.v3;

namespace Snugshelf.IntegrationTests;

public sealed class CollectionOrderTests
{
    private sealed class Unmarked;

    [Fact]
    public void Marked_collection_starts_first_and_every_other_collection_is_kept()
    {
        var assembly = new XunitTestAssembly(typeof(CollectionOrderTests).Assembly, null, null, null, null, null, null);
        var others = Enumerable.Range(0, 20).Select(i => new XunitTestCollection(assembly, i % 2 == 0 ? typeof(Unmarked) : null, false, $"other {i}", $"other-{i}")).ToList();
        var marked = new XunitTestCollection(assembly, typeof(TranscodeCollection), false, "transcode", "transcode");
        IReadOnlyCollection<XunitTestCollection> input = [.. others.Take(10), marked, .. others.Skip(10)];

        var ordered = new StartFirstCollectionOrderer().OrderTestCollections(input);

        Assert.Same(marked, ordered.First());
        Assert.Equal(input.Select(c => c.UniqueID).Order(StringComparer.Ordinal), ordered.Select(c => c.UniqueID).Order(StringComparer.Ordinal));
    }
}
