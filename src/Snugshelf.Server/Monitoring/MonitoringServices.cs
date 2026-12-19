using Microsoft.Extensions.DependencyInjection;
using Snugshelf.Server.Startup;
using Snugshelf.Streaming.Transcoding;

namespace Snugshelf.Server.Monitoring;

public static class MonitoringServices
{
    /// <summary>Messdienst des Admin-Dashboards (D118): Prozesse, GPU, Bandbreite.</summary>
    public static IServiceCollection AddSnugshelfMonitoring(this IServiceCollection services)
    {
        services.AddSingleton<TrafficCounter>();
        services.AddSingleton<IProcessUsageProbe, ProcessUsageProbe>();
        services.AddSingleton<NvidiaSmiGpuProbe>();
        services.AddSingleton<IGpuProbe>(sp => sp.GetRequiredService<NvidiaSmiGpuProbe>());
        services.AddHostedService(sp => sp.GetRequiredService<NvidiaSmiGpuProbe>());
        services.AddSingleton(sp => new ResourceMonitor(sp.GetRequiredService<IProcessUsageProbe>(), sp.GetRequiredService<IGpuProbe>(),
            sp.GetRequiredService<TrafficCounter>(), () => sp.GetRequiredService<ITranscodeManager>().ProcessIds(),
            sp.GetRequiredService<StartupCompletion>(), sp.GetRequiredService<TimeProvider>()));
        services.AddSingleton<IResourceMonitor>(sp => sp.GetRequiredService<ResourceMonitor>());
        services.AddHostedService(sp => sp.GetRequiredService<ResourceMonitor>());
        return services;
    }
}
