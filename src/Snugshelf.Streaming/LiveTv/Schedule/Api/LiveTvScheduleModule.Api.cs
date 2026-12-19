using Microsoft.Extensions.DependencyInjection;
using Snugshelf.Core.LiveTv;
using Snugshelf.Streaming.LiveTv.Schedule.Api;

namespace Snugshelf.Streaming.LiveTv.Schedule;

public static partial class LiveTvScheduleModule
{
    static partial void AddApi(IServiceCollection services)
    {
        services.AddSingleton<ChannelLogoFiles>();
        services.AddSingleton<ILiveTvChannels, LiveTvChannelService>();
        services.AddSingleton<IFillerPresets, FillerPresetService>();
        services.AddSingleton<IChannelAudioPins, ChannelAudioPinService>();
    }
}
