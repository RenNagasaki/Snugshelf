using Microsoft.Extensions.DependencyInjection;

namespace Snugshelf.Streaming.LiveTv.Runs;

/// <summary>DI of live HLS: channel runs, live sessions and its play handler (plan <c>m6-livehls</c>), called by <c>StreamingModule.AddSnugshelfStreaming</c>.</summary>
public static class LiveHlsModule
{
    public static IServiceCollection AddSnugshelfLiveHls(this IServiceCollection services) => services;
}
