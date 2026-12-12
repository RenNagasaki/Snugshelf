using Microsoft.Extensions.DependencyInjection;

namespace Snugshelf.Metadata.Anime;

/// <summary>Registration of the anime season list (D155 (j)): AniList client, Fribb mapping cache and its daily job.</summary>
public static class AnimeServices
{
    public static IServiceCollection AddSnugshelfAnime(this IServiceCollection services) => services;
}
