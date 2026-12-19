using System.Text.Json;
using System.Text.Json.Nodes;
using Snugshelf.Addons.Abstractions.Jobs;
using Snugshelf.Addons.Abstractions.Store;

namespace Snugshelf.Addons.Fixtures.Full;

/// <summary>The registered lock, shared by the job and the lock endpoints.</summary>
internal sealed record FullLock(AddonLockKey LockKey);

/// <summary>
/// Job <c>work</c>: takes the lock instance <c>job</c>, counts <c>count:job</c> and sets the result <c>{ "runs": n }</c>.
/// The parameter <c>{ "fail": true }</c> ends it with the local code <c>requested</c>.
/// </summary>
internal sealed class WorkJob(IAddonStore store, IAddonLocks locks, FullLock fullLock) : IAddonJobHandler
{
    public const string FailCode = "requested";

    public async Task RunAsync(IAddonJobContext context, CancellationToken cancellationToken)
    {
        if (context.Parameters.ValueKind == JsonValueKind.Object
            && context.Parameters.TryGetProperty("fail", out var fail)
            && fail.ValueKind == JsonValueKind.True)
        {
            context.Fail(FailCode);
        }

        await using (await locks.AcquireAsync([fullLock.LockKey.Key("job")], cancellationToken))
        {
            context.ReportProgress(0, 1);
            await FixtureState.IncrementAsync(store, "job", cancellationToken);
            var counters = await FixtureState.CountersAsync(store, cancellationToken);
            context.SetResult(new JsonObject { ["runs"] = counters["job"] });
            context.ReportProgress(1, 1);
        }
    }
}

/// <summary>Timer <c>tick</c> (1 minute): counts <c>count:timer</c>.</summary>
internal sealed class TickTimer(IAddonStore store) : IAddonTimer
{
    public Task RunAsync(CancellationToken cancellationToken) => FixtureState.IncrementAsync(store, "timer", cancellationToken);
}
