using Microsoft.Extensions.DependencyInjection;

namespace Snugshelf.Streaming.LiveTv.Schedule;

/// <summary>
/// DI of channels, schedule engine, fillers, guide and maintenance (<c>m6-schedule</c>), called at the end of
/// <c>StreamingModule.AddSnugshelfStreaming</c>. Each task of the plan implements one hook in its own file
/// (<c>LiveTvScheduleModule.*.cs</c>, always in this namespace); an unimplemented hook compiles to nothing.
/// </summary>
public static partial class LiveTvScheduleModule
{
    public static IServiceCollection AddSnugshelfLiveTvSchedule(this IServiceCollection services)
    {
        AddEngine(services);
        AddSequencer(services);
        AddFillers(services);
        AddRating(services);
        AddApi(services);
        AddMaintenance(services);
        AddJobs(services);
        return services;
    }

    static partial void AddEngine(IServiceCollection services);

    static partial void AddSequencer(IServiceCollection services);

    static partial void AddFillers(IServiceCollection services);

    static partial void AddRating(IServiceCollection services);

    static partial void AddApi(IServiceCollection services);

    static partial void AddMaintenance(IServiceCollection services);

    static partial void AddJobs(IServiceCollection services);
}
