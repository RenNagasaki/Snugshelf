using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Snugshelf.Core.LiveTv;
using Snugshelf.Core.Playback;
using Snugshelf.Data.Lifecycle;

namespace Snugshelf.Streaming.LiveTv.Runs;

/// <summary>DI of live HLS: channel runs, live sessions and its play handler (plan <c>m6-livehls</c>), called by <c>StreamingModule.AddSnugshelfStreaming</c>.</summary>
public static class LiveHlsModule
{
    public static IServiceCollection AddSnugshelfLiveHls(this IServiceCollection services)
    {
        services.AddSingleton<LiveProfiles>();
        services.AddSingleton<LiveChannelAccess>();
        services.AddSingleton<LiveSessions>();
        services.AddSingleton<ILiveSessions>(sp => sp.GetRequiredService<LiveSessions>());
        services.AddSingleton<LiveViewerAdvance>();
        services.AddSingleton<LiveViewerProgress>();
        services.AddSingleton<LiveViewerActions>();
        services.AddSingleton<IStartupStep, LiveSessionStartupStep>();
        services.TryAddSingleton<LiveRunOptions>();
        services.AddSingleton<ChannelRunSources>();
        services.AddSingleton<ChannelRuns>();
        services.AddSingleton<IChannelRuns>(sp => sp.GetRequiredService<ChannelRuns>());
        services.AddSingleton<ILiveStreams>(sp => sp.GetRequiredService<ChannelRuns>());
        services.AddHostedService<LiveRunStartupCleanup>();
        services.AddSingleton<IShutdownStep, LiveRunShutdownStep>();
        services.AddHostedService<LiveRunSweeper>();
        // Never TryAdd: the stitch module registers its handler for the same service type first, the dispatch takes the last of a mode.
        services.AddSingleton<LiveHlsPlayHandler>();
        services.AddSingleton<IChannelPlayHandler>(sp => sp.GetRequiredService<LiveHlsPlayHandler>());
        services.AddSingleton<LiveIptvTuneIn>();
        return services;
    }
}
