using Microsoft.Extensions.DependencyInjection;
using Snugshelf.Core.Jobs;
using Snugshelf.Core.LiveTv;

namespace Snugshelf.Data.LiveTv;

/// <summary>
/// Wave 0 implementation of <see cref="IChannelScheduleRequests"/> (D136): one <c>channel-schedule</c> job per request,
/// merged by the scheduler while queued. Enqueues nothing while no handler for the kind is registered, so wave 0
/// produces no failing jobs.
/// </summary>
public sealed class ChannelScheduleRequests(IServiceProvider services) : IChannelScheduleRequests
{
    public async Task RequestAsync(IReadOnlyCollection<ChannelScheduleRequest> requests, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(requests);
        if (requests.Count == 0)
            return;
        // Resolved on the call: a constructor dependency forms a DI cycle through ItemPurgeJobHandler.
        var scheduler = services.GetRequiredService<IJobScheduler>();
        if (!scheduler.CanRun(JobKinds.ChannelSchedule))
            return;
        foreach (var request in requests)
            await scheduler.EnqueueAsync(ChannelScheduleJobParameters.For(request), cancellationToken).ConfigureAwait(false);
    }
}
