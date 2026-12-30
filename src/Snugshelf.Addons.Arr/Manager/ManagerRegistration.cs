using Microsoft.Extensions.DependencyInjection;
using Snugshelf.Addons.Abstractions.Building;

namespace Snugshelf.Addons.Arr;

internal static class ManagerRegistration
{
    public static void Register(IFirstPartyBuilder builder)
    {
        ArgumentNullException.ThrowIfNull(builder);

        builder.Services.AddSingleton<ArrServiceOpener>();
        builder.Services.AddSingleton<ArrOwnershipService>();
        builder.Services.AddSingleton<ArrDateAdded>();
        builder.Services.AddSingleton<SonarrMediaManager>();
        builder.Services.AddSingleton<RadarrMediaManager>();
        builder.AddMediaManager<SonarrMediaManager>(ArrNames.Sonarr);
        builder.AddMediaManager<RadarrMediaManager>(ArrNames.Radarr);
    }
}
