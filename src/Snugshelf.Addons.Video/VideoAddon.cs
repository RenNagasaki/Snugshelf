using Snugshelf.Addons.Abstractions;
using Snugshelf.Addons.Abstractions.Building;

namespace Snugshelf.Addons.Video;

public sealed class VideoAddon : IAddon
{
    public void Configure(IAddonBuilder builder)
    {
        ArgumentNullException.ThrowIfNull(builder);

        // Registration order is the order of GET /library-types and of the WebUI type choice (movies preselected).
        builder.AddLibraryType<MoviesType>(VideoTypeNames.Movies);
        builder.AddLibraryType<ShowsType>(VideoTypeNames.Shows);
        builder.AddLibraryType<ClipsType>(VideoTypeNames.Clips);

        builder.AddItemView<MovieView>(VideoKinds.Movie);
        builder.AddItemView<ShowView>(VideoKinds.Show);
        builder.AddItemView<SeasonView>(VideoKinds.Season);
        builder.AddItemView<EpisodeView>(VideoKinds.Episode, VideoKinds.Clip);

        builder.AddThemeSource<TvThemesSource>(TvThemesSource.Name);
    }
}
