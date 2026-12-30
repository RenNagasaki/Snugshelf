using Microsoft.Extensions.DependencyInjection;
using Snugshelf.Addons.Abstractions.Building;

namespace Snugshelf.Addons.Tmdb;

internal static class AnimeRegistration
{
    public static void Register(IAddonBuilder builder)
    {
        ArgumentNullException.ThrowIfNull(builder);

        builder.Services.AddSingleton<AniListClient>();
        builder.Services.AddSingleton<AnimeMappingStore>();
        builder.Services.AddSingleton<IAnimeCurrentSeason, AnimeCurrentSeason>();
        builder.AddJob<AnimeMappingJob>(AnimeNames.Mapping);
        builder.AddTimer<AnimeMappingTimer>(AnimeNames.Mapping, AnimeMappingTimer.Interval, AnimeMappingTimer.FirstRunAfter);
    }
}
