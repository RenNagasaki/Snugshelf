using Microsoft.Extensions.DependencyInjection;
using Snugshelf.Core.LiveTv;
using Snugshelf.Core.Playback;

namespace Snugshelf.Streaming.LiveTv.Stitch;

/// <summary>DI of client stitching (plan <c>m6-stitch</c>), called by <c>StreamingModule.AddSnugshelfStreaming</c>.</summary>
public static class StitchModule
{
    // No TryAdd: the play dispatch takes the last handler per mode, so a test handler registered afterwards still wins.
    public static IServiceCollection AddSnugshelfLiveTvStitch(this IServiceCollection services)
    {
        services.AddSingleton<IChannelProgramItems, ChannelProgramItems>();
        services.AddSingleton<IPreloadSessions, PreloadSessions>();
        services.AddSingleton<IChannelPlayHandler, StitchPlayHandler>();
        return services;
    }
}
