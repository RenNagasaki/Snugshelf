using ItemViewer = Snugshelf.Core.Items.ItemViewer;
using Snugshelf.Addons.Abstractions.Views;
using Snugshelf.Core.Entities;
using Snugshelf.Core.Events;
using Snugshelf.Core.Items.Kinds;
using Snugshelf.Metadata.Discover;
using Snugshelf.Metadata.Providers;
using Snugshelf.Server.Localization;
using Snugshelf.Server.Views.Engine.Blocks;

namespace Snugshelf.Server.Views.Routes.Browse;

/// <summary>One Discover list of a view: its category, list and kind (the kind matters for anime only).</summary>
public sealed record DiscoverRow(DiscoverCategory Category, DiscoverList List, DiscoverKind Kind);

/// <summary>
/// Discover lists as <c>hubRow</c>s of <c>DiscoverEntry</c> cards over <c>discover</c> (first page inline, the second
/// as <c>next</c>), for <c>discover</c> and the library Stoebern tab. A list TMDB cannot answer is left out; the card's
/// badge is the availability label (store policy through the enrichment).
/// </summary>
public sealed class DiscoverRows(DiscoverService discover, ViewModels models, IServerTexts texts)
{
    /// <summary>
    /// The lists of the library Stoebern tab (D155): the content kind of the library's top-level kind, the anime category with
    /// the anime switch; none without a content kind.
    /// </summary>
    public static IReadOnlyList<DiscoverRow> ForLibrary(ContentKind? content, bool anime)
    {
        if (content is null)
            return [];
        var shows = content == ContentKind.Series;
        var kind = shows ? DiscoverKind.Show : DiscoverKind.Movie;
        var category = anime ? DiscoverCategory.Anime : shows ? DiscoverCategory.Shows : DiscoverCategory.Movies;
        DiscoverList[] lists = shows
            ? [DiscoverList.Trending, DiscoverList.Popular, DiscoverList.TopRated, DiscoverList.OnTheAir, DiscoverList.AiringToday, DiscoverList.Upcoming]
            : [DiscoverList.Trending, DiscoverList.Popular, DiscoverList.TopRated, DiscoverList.NowPlaying, DiscoverList.Upcoming];
        return [.. lists.Append(DiscoverList.CurrentSeason).Where(l => anime || l != DiscoverList.CurrentSeason).Select(l => new DiscoverRow(category, l, kind))];
    }

    /// <summary>The lists of <c>discover</c>: trending, popular, top rated, now playing and upcoming of movies, then of shows.</summary>
    public static IReadOnlyList<DiscoverRow> ForDiscover()
    {
        DiscoverList[] lists = [DiscoverList.Trending, DiscoverList.Popular, DiscoverList.TopRated, DiscoverList.NowPlaying, DiscoverList.Upcoming];
        return [.. lists.Select(l => new DiscoverRow(DiscoverCategory.Movies, l, DiscoverKind.Movie)),
            .. lists.Select(l => new DiscoverRow(DiscoverCategory.Shows, l, DiscoverKind.Show))];
    }

    /// <summary>One section per list that answers with titles, in the order of <paramref name="rows"/>.</summary>
    public async Task<IReadOnlyList<ViewSection>> BuildAsync(ItemViewer viewer, string language, IReadOnlyList<DiscoverRow> rows, bool withCategory,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(rows);
        var pages = await Task.WhenAll(rows.Select(r => discover.ListAsync(viewer, r.Category, r.List, r.Kind, 1, cancellationToken))).ConfigureAwait(false);
        var sections = new List<ViewSection>();
        foreach (var (row, page) in rows.Zip(pages))
        {
            if (page.Value is not { Items.Count: > 0 } view)
                continue;
            var path = SourceLink.WithQuery("discover", SourceLink.Query(
                ("category", ViewBlocks.ApiName(row.Category)), ("list", ViewBlocks.ApiName(row.List)), ("kind", ViewBlocks.ApiName(row.Kind))));
            var source = SourceLink.For("discover", path + "&page=1", view.TotalPages > 1 ? path + "&page=2" : null);
            var title = ListTitle(language, row);
            if (withCategory)
            {
                var category = texts.Format(language, row.Category == DiscoverCategory.Movies ? TextKeys.BrowseDiscoverMovies : TextKeys.BrowseDiscoverShows);
                title = texts.Format(language, TextKeys.BrowseDiscoverRow, new Dictionary<string, object?> { ["category"] = category, ["list"] = title });
            }
            sections.Add(ViewBlocks.Section(
                $"{ViewBlocks.ApiName(row.Category)}-{ViewBlocks.ApiName(row.List)}",
                ViewBlocks.ListOf("hubRow", ViewBlocks.ItemCard(extra: ValueMap.Of(("badge", PropValue.Bind("labels.availability"))))),
                title: title,
                data: models.List("DiscoverEntry", view.Items, source),
                staleOn: [ClientEventTypes.RequestChanged, ClientEventTypes.LibraryChanged, ClientEventTypes.ItemState]));
        }
        return sections;
    }

    private string ListTitle(string language, DiscoverRow row)
    {
        var movie = row.Kind == DiscoverKind.Movie;
        var key = row.List switch
        {
            DiscoverList.Trending => TextKeys.BrowseDiscoverTrending,
            DiscoverList.Popular => TextKeys.BrowseDiscoverPopular,
            DiscoverList.TopRated => TextKeys.BrowseDiscoverTopRated,
            DiscoverList.NowPlaying => movie ? TextKeys.BrowseDiscoverNowPlayingMovie : TextKeys.BrowseDiscoverOnTheAir,
            DiscoverList.Upcoming => movie ? TextKeys.BrowseDiscoverUpcomingMovie : TextKeys.BrowseDiscoverUpcomingShow,
            DiscoverList.OnTheAir => TextKeys.BrowseDiscoverOnTheAir,
            DiscoverList.AiringToday => TextKeys.BrowseDiscoverAiringToday,
            _ => TextKeys.BrowseDiscoverCurrentSeason,
        };
        return texts.Format(language, key);
    }
}
