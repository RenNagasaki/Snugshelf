using Snugshelf.Core.Feeds;
using Snugshelf.Core.Jobs;

namespace Snugshelf.Core.Tests.Feeds;

/// <summary>The job kind <c>feed-fetch</c> (decision 8 of plan <c>m8-ext-import-feeds</c>): target, merge, exclusive run.</summary>
public sealed class FeedFetchJobParametersTests
{
    [Fact]
    public void A_request_for_one_source_targets_it_and_one_without_a_source_has_no_target()
    {
        var source = Guid.CreateVersion7();

        var one = FeedFetchJobParameters.For(source);
        var all = FeedFetchJobParameters.For(null);

        Assert.Equal(("feed-fetch", "FeedSource", (Guid?)source, "{}"), (one.Kind, one.TargetType, one.TargetId, one.Parameters));
        Assert.Equal(("feed-fetch", (string?)null, (Guid?)null, "{}"), (all.Kind, all.TargetType, all.TargetId, all.Parameters));
    }

    [Fact]
    public void The_kind_merges_while_queued_runs_exclusively_and_is_no_admin_job()
    {
        Assert.Contains(JobKinds.FeedFetch, JobKinds.All);
        Assert.Contains(JobKinds.FeedFetch, JobKinds.RunExclusive);
        Assert.DoesNotContain(JobKinds.FeedFetch, JobKinds.StartableByAdmin);
        Assert.DoesNotContain(JobKinds.FeedFetch, JobKinds.OnePerTarget);
        Assert.Equal("{}", JobKinds.MergeWhileQueued[JobKinds.FeedFetch]("{}", "{}"));
    }
}
