using Snugshelf.Core.Jobs;
using Snugshelf.Core.Playback;

namespace Snugshelf.Core.Tests;

public class TrickplayContractsTests
{
    private static readonly Guid A = new("00000000-0000-7000-8000-00000000000a");
    private static readonly Guid B = new("00000000-0000-7000-8000-00000000000b");

    [Fact]
    public void Merge_unites_item_lists_and_keeps_force()
    {
        var merged = TrickplayJobParameters.Merge(new([A]), new([B, A], Force: true));

        Assert.Equal([A, B], merged.ItemIds);
        Assert.True(merged.Force);
    }

    [Fact]
    public void Merge_with_a_whole_library_request_covers_the_whole_library()
    {
        Assert.Null(TrickplayJobParameters.Merge(new([A]), new()).ItemIds);
        Assert.Null(TrickplayJobParameters.Merge(new(), new([B])).ItemIds);
    }

    [Fact]
    public void Item_lists_beyond_the_id_limit_become_the_whole_library()
    {
        var limit = Enumerable.Range(0, JobParameterLimits.MaxIds).Select(_ => Guid.NewGuid()).ToList();

        Assert.Equal(JobParameterLimits.MaxIds, TrickplayJobParameters.ForItems(limit).ItemIds!.Count);
        Assert.Null(TrickplayJobParameters.ForItems([.. limit, A]).ItemIds);
        Assert.Null(TrickplayJobParameters.Merge(TrickplayJobParameters.ForItems(limit), new([A])).ItemIds);
    }

    [Fact]
    public void Merge_json_is_registered_for_the_kind()
    {
        var json = JobKinds.MergeWhileQueued[JobKinds.Trickplay]($$"""{"itemIds":["{{A}}"]}""", """{"force":true}""");

        Assert.Equal("""{"itemIds":null,"force":true}""", json);
    }
}
