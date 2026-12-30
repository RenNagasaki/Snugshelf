using Microsoft.Extensions.DependencyInjection;
using Snugshelf.Addons.Abstractions.Building;

namespace Snugshelf.Addons.Arr;

/// <summary>The request backends in registry order: Sonarr, then Radarr.</summary>
internal static class RequestsRegistration
{
    public static void Register(IFirstPartyBuilder builder)
    {
        ArgumentNullException.ThrowIfNull(builder);

        builder.Services.AddSingleton<ArrRequestSender>();
        builder.Services.AddSingleton<SonarrRequestBackend>();
        builder.Services.AddSingleton<RadarrRequestBackend>();
        builder.AddRequestBackend<SonarrRequestBackend>(ArrNames.Sonarr);
        builder.AddRequestBackend<RadarrRequestBackend>(ArrNames.Radarr);
    }
}
