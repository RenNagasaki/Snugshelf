using Microsoft.Extensions.DependencyInjection;
using Snugshelf.Data.Export;
using Snugshelf.Data.Lifecycle;
using Snugshelf.Streaming.LiveTv.Schedule.Maintenance;

namespace Snugshelf.Streaming.LiveTv.Schedule;

public static partial class LiveTvScheduleModule
{
    static partial void AddMaintenance(IServiceCollection services)
    {
        services.AddSingleton<IHousekeepingStep, ChannelProgramRetentionStep>();
        services.AddSingleton<IHousekeepingStep, ChannelLogoStep>();
        services.AddSingleton<IStartupStep, FillersUnavailableStep>();
        services.AddSingleton<IUserExportPart, ChannelExportPart>();
        services.AddSingleton<IUserExportPart, ChannelMembershipExportPart>();
        services.AddSingleton<IUserExportPart, FillerPresetExportPart>();
    }
}
