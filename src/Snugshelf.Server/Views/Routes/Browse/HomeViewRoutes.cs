using Snugshelf.Addons.Abstractions.Views;
using Snugshelf.Data.Home;
using Snugshelf.Metadata.Surprise;
using Snugshelf.Server.Localization;
using Snugshelf.Server.Views.Engine;
using Snugshelf.Server.Views.Engine.Blocks;

namespace Snugshelf.Server.Views.Routes.Browse;

/// <summary><c>home</c> (VIEWS.md 8.2): the user's home shelves over <c>getHome</c>, see <see cref="HomeSections"/>; a search button in the toolbar.</summary>
public sealed class HomeViewRoute(HomeSections home, IServerTexts texts) : IViewRoute
{
    public const string Route = "home";

    public const string EmptySection = "empty";

    public string Pattern => Route;

    public async Task<ViewDocument?> BuildAsync(ViewRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        var sections = await home.BuildAsync(request, null, cancellationToken).ConfigureAwait(false);
        if (sections.Count == 0)
            sections = [BrowseBlocks.EmptySection(EmptySection, ViewBlocks.EmptyState(texts.Format(request.Language, TextKeys.BrowseHomeEmpty)))];
        return request.Document(texts.Format(request.Language, TextKeys.BrowseHomeTitle), ViewKind.Page, sections, [ViewBlocks.SearchButton(texts, request.Language)]);
    }
}

/// <summary>
/// <c>surprise</c> and <c>surprise?libraryId=&amp;seed=</c> (D163): the pick of <c>getSurprise</c> answers a document that
/// redirects to <c>item/&lt;id&gt;</c>; without a pick an empty state. A malformed value counts as absent.
/// </summary>
public sealed class SurpriseViewRoute(SurpriseService surprise, IHomeSeedSource seeds, IServerTexts texts) : IViewRoute
{
    public const string Route = "surprise";

    public const string EmptySection = "empty";

    public string Pattern => Route;

    public async Task<ViewDocument?> BuildAsync(ViewRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        var filter = new SurpriseFilter(BrowseBlocks.Guid(request.QueryValue("libraryId")));
        var seed = BrowseBlocks.Int(request.QueryValue("seed")) ?? seeds.Next();
        if (await surprise.PickAsync(request.Viewer, filter, seed, cancellationToken).ConfigureAwait(false) is { } card)
            return request.Redirect("item/" + card.Id);
        var title = texts.Format(request.Language, TextKeys.BrowseSurpriseTitle);
        return request.Document(title, ViewKind.Page,
            [BrowseBlocks.EmptySection(EmptySection, ViewBlocks.EmptyState(title, texts.Format(request.Language, TextKeys.BrowseSurpriseEmpty)))]);
    }
}
