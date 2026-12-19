using Microsoft.Extensions.DependencyInjection;
using Snugshelf.Streaming.LiveTv.Schedule.Engine;
using Snugshelf.Streaming.LiveTv.Schedule.Engine.Fillers;

namespace Snugshelf.Streaming.LiveTv.Schedule;

public static partial class LiveTvScheduleModule
{
    static partial void AddFillers(IServiceCollection services)
    {
        services.AddSingleton<IFillerPlanner, FillerPlanner>();
    }
}
