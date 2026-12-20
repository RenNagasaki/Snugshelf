using Snugshelf.LibraryTypes.Video;
using Snugshelf.Server.Addons.Registries;

namespace Snugshelf.Server.Views.Kinds.Video;

public static class VideoViewServices
{
    /// <summary>The <c>item/{id}</c> builders of movies, shows, seasons, episodes and clips as built-in contributions (D168 (2); the video addon plan moves them).</summary>
    public static IServiceCollection AddVideoItemViews(this IServiceCollection services)
    {
        services.AddSingleton<VideoSections>();
        services.AddSingleton<SimilarSection>();
        services.AddSingleton<MovieViewBuilder>();
        services.AddSingleton<ShowViewBuilder>();
        services.AddSingleton<SeasonViewBuilder>();
        services.AddSingleton<EpisodeViewBuilder>();
        services.AddSingleton(new BuiltInItemView([VideoKinds.Movie.Value], typeof(MovieViewBuilder)));
        services.AddSingleton(new BuiltInItemView([VideoKinds.Show.Value], typeof(ShowViewBuilder)));
        services.AddSingleton(new BuiltInItemView([VideoKinds.Season.Value], typeof(SeasonViewBuilder)));
        services.AddSingleton(new BuiltInItemView([VideoKinds.Episode.Value, VideoKinds.Clip.Value], typeof(EpisodeViewBuilder)));
        return services;
    }
}
