using Snugshelf.Core.Data;
using Snugshelf.Core.Jobs;
using Snugshelf.Core.LiveTv;

namespace Snugshelf.Streaming.LiveTv.Schedule.Jobs;

/// <summary>
/// Job <c>channel-schedule</c> (LIVE_TV "Job, lock and event", D136): takes <c>channel:{id}</c> of the target, runs the
/// operation of <see cref="ChannelScheduleJobParameters"/> through <see cref="ChannelScheduleBuilder"/> and writes its
/// counters. A vanished channel or an owner without a viewer ends the job <c>Succeeded</c> with the matching counter.
/// </summary>
public sealed class ChannelScheduleJobHandler(ChannelScheduleBuilder builder, IJobLock locks) : IJobHandler
{
    public string Kind => JobKinds.ChannelSchedule;

    public async Task RunAsync(IJobContext context, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        if (context.TargetId is not { } channelId)
        {
            context.SetResult(ChannelScheduleOutcome.ChannelVanished.Counters);
            return;
        }
        var parameters = context.ReadParameters<ChannelScheduleJobParameters>() ?? new ChannelScheduleJobParameters(ChannelScheduleOperation.Extend);
        ChannelScheduleOutcome outcome;
        await using (await locks.AcquireAsync(JobLockKeys.Channel(channelId), cancellationToken).ConfigureAwait(false))
            outcome = await builder.RunAsync(channelId, parameters.Operation, parameters.At, cancellationToken).ConfigureAwait(false);
        context.SetResult(outcome.Counters);
    }
}
