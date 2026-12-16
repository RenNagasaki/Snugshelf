using Snugshelf.Server.Views.Engine;

namespace Snugshelf.Server.Views.Kinds.Video;

public static class VideoViewServices
{
    /// <summary>The <c>item/{id}</c> builders of movies, shows, seasons, episodes and clips (ADDONS.md 5.2: the video addon takes them over in wave 2).</summary>
    public static IServiceCollection AddVideoItemViews(this IServiceCollection services)
    {
        services.AddSingleton<VideoSections>();
        services.AddSingleton<SimilarSection>();
        services.AddSingleton<IItemViewBuilder, MovieViewBuilder>();
        services.AddSingleton<IItemViewBuilder, ShowViewBuilder>();
        services.AddSingleton<IItemViewBuilder, SeasonViewBuilder>();
        services.AddSingleton<IItemViewBuilder, EpisodeViewBuilder>();
        return services;
    }
}
