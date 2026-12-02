using Microsoft.Extensions.DependencyInjection;
using Snugshelf.Streaming.LiveTv.Schedule.Triggers;

namespace Snugshelf.Streaming.LiveTv.Schedule;

public static partial class LiveTvScheduleModule
{
    static partial void AddRating(IServiceCollection services)
    {
        services.AddSingleton<ChannelRatingCalculator>();
        services.AddSingleton<ChannelTriggerQueue>();
        services.AddSingleton<ChannelTriggerProcessor>();
        services.AddHostedService<ChannelTriggerService>();
    }
}
