using Microsoft.Extensions.DependencyInjection;
using Snugshelf.Core.Jobs;
using Snugshelf.Core.LiveTv;
using Snugshelf.Streaming.LiveTv.Schedule.Jobs;

namespace Snugshelf.Streaming.LiveTv.Schedule;

public static partial class LiveTvScheduleModule
{
    static partial void AddJobs(IServiceCollection services)
    {
        services.AddSingleton<ChannelScheduleBuilder>();
        services.AddSingleton<IChannelSchedule>(sp => sp.GetRequiredService<ChannelScheduleBuilder>());
        services.AddSingleton<IJobHandler, ChannelScheduleJobHandler>();
        services.AddSingleton<ChannelScheduleTicker>();
        services.AddHostedService(sp => sp.GetRequiredService<ChannelScheduleTicker>());
    }
}
