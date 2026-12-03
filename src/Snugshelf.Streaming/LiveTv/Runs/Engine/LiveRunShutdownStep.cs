using Microsoft.Extensions.DependencyInjection;
using Snugshelf.Data.Lifecycle;

namespace Snugshelf.Streaming.LiveTv.Runs;

/// <summary>Shutdown step 3 (<see cref="ShutdownOrder.Transcode"/>): every channel run and timeshift stream ends.</summary>
public sealed class LiveRunShutdownStep(IServiceProvider services) : IShutdownStep
{
    public int Order => ShutdownOrder.Transcode;

    public string Name => "live-runs";

    public Task RunAsync(CancellationToken cancellationToken) => services.GetRequiredService<ChannelRuns>().StopAllAsync(cancellationToken);
}
