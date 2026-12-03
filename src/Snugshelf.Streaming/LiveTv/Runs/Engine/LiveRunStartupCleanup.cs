using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

namespace Snugshelf.Streaming.LiveTv.Runs;

/// <summary>
/// Removes what a previous process left in <c>{Paths:Transcode}/live/</c> when the host starts; no run survives a restart.
/// A hosted service, not a startup step: slot 11 holds only the session steps (<c>live-sessions</c>, <c>sessions</c>), and
/// every run start empties its own folder anyway. The runtime is resolved here, so the OpenAPI export starts without settings.
/// </summary>
public sealed class LiveRunStartupCleanup(IServiceProvider services) : IHostedService
{
    public Task StartAsync(CancellationToken cancellationToken)
    {
        ChannelRuns runs;
        try
        {
            runs = services.GetRequiredService<ChannelRuns>();
        }
#pragma warning disable CA1031 // Without settings (OpenAPI export) there is nothing to clean.
        catch (Exception)
#pragma warning restore CA1031
        {
            return Task.CompletedTask;
        }
        ChannelRuns.DeleteFolder(runs.Root);
        return Task.CompletedTask;
    }

    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;
}
