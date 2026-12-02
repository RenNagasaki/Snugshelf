using Microsoft.Extensions.DependencyInjection;

namespace Snugshelf.Streaming.LiveTv.Stitch;

/// <summary>DI of client stitching (plan <c>m6-stitch</c>), called by <c>StreamingModule.AddSnugshelfStreaming</c>.</summary>
public static class StitchModule
{
    public static IServiceCollection AddSnugshelfLiveTvStitch(this IServiceCollection services) => services;
}
