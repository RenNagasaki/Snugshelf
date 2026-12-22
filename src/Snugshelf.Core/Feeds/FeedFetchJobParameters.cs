using System.Text.Json;
using Snugshelf.Core.Jobs;

namespace Snugshelf.Core.Feeds;

/// <summary>
/// Parameters of <c>feed-fetch</c> (decision 8): the target alone says what to fetch, one <c>FeedSource</c>
/// (<see cref="JobTargetTypes.FeedSource"/>, enqueued by <c>followFeed</c> for a new source) or, without a target, every
/// source with a follow (the timer). Requests for the same target merge while queued (<see cref="JobKinds.MergeWhileQueued"/>).
/// </summary>
public sealed record FeedFetchJobParameters
{
    /// <summary>The request to fetch <paramref name="feedSourceId"/>, or every followed source when it is <c>null</c>.</summary>
    public static JobRequest For(Guid? feedSourceId) =>
        JobRequest.Create(JobKinds.FeedFetch, feedSourceId is null ? null : JobTargetTypes.FeedSource, feedSourceId, new FeedFetchJobParameters());

    /// <summary>Two queued requests of one target are the same fetch.</summary>
    public static FeedFetchJobParameters Merge(FeedFetchJobParameters queued, FeedFetchJobParameters incoming)
    {
        ArgumentNullException.ThrowIfNull(queued);
        ArgumentNullException.ThrowIfNull(incoming);
        return queued;
    }

    public static string MergeJson(string queued, string incoming) =>
        JsonSerializer.Serialize(Merge(Read(queued), Read(incoming)), JobJson.Options);

    private static FeedFetchJobParameters Read(string json) =>
        JsonSerializer.Deserialize<FeedFetchJobParameters>(json, JobJson.Options) ?? new FeedFetchJobParameters();
}
