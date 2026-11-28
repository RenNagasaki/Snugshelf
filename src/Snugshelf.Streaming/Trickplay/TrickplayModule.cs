using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Snugshelf.Core.Jobs;
using Snugshelf.Data.Lifecycle;

namespace Snugshelf.Streaming.Trickplay;

/// <summary>DI der Vorschaubilder (D126), aufgerufen von <c>StreamingModule.AddSnugshelfStreaming</c>.</summary>
public static class TrickplayModule
{
    public static IServiceCollection AddSnugshelfTrickplay(this IServiceCollection services)
    {
        services.TryAddSingleton<TrickplayOptions>();
        services.AddSingleton<TrickplayFiles>();
        services.AddSingleton<TrickplayExtractor>();
        services.AddSingleton<TrickplayService>();
        services.AddSingleton<IJobHandler, TrickplayJobHandler>();
        services.AddSingleton<IHousekeepingStep, TrickplayCacheStep>();
        services.AddHostedService<TrickplayScanSubscriber>();
        return services;
    }
}
