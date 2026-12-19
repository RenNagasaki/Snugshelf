using Microsoft.Extensions.DependencyInjection;
using Snugshelf.Streaming.LiveTv.Schedule.Audience;
using Snugshelf.Streaming.LiveTv.Schedule.Engine;

namespace Snugshelf.Streaming.LiveTv.Schedule;

public static partial class LiveTvScheduleModule
{
    static partial void AddEngine(IServiceCollection services)
    {
        services.AddSingleton<ScheduleCalendar>();
        services.AddSingleton<ChannelAudienceLoader>();
        services.AddSingleton<ChannelEvents>();
    }
}
