using Microsoft.Extensions.DependencyInjection;
using Snugshelf.Streaming.LiveTv.Schedule.Engine;

namespace Snugshelf.Streaming.LiveTv.Schedule;

public static partial class LiveTvScheduleModule
{
    static partial void AddSequencer(IServiceCollection services)
    {
        // IFillerPlanner comes from the Fillers hook; the factory keeps the host's build-time validation independent of it.
        services.AddSingleton(sp => new ScheduleEngine(sp.GetRequiredService<IFillerPlanner>(), sp.GetRequiredService<ScheduleCalendar>()));
    }
}
