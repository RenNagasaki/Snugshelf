using Snugshelf.Addons.Abstractions.ViewContributions;
using Snugshelf.Addons.Abstractions.Views;
using Snugshelf.Core.Entities;
using Snugshelf.Core.Events;
using Snugshelf.Core.Items.Kinds;
using Snugshelf.Metadata.Items;
using Snugshelf.Server.Api;
using Snugshelf.Server.Addons.Loading;
using Snugshelf.Server.Localization;
using Snugshelf.Server.Search;
using Snugshelf.Server.Views.Engine;
using Snugshelf.Server.Views.Engine.Blocks;

namespace Snugshelf.Server.Views.Routes.Browse;

/// <summary>
/// <c>search</c> and <c>search?q=</c> (VIEWS.md 8.2): a <c>searchField</c> that navigates here with <c>q</c>, then one
/// section per result kind (movies, shows, episodes, people) over <c>search</c>, then the <c>search.results</c> sections of
/// the available addons (by addon id and registration order; one that fails or is late is left out). Without a valid
/// query a hint, without hits an empty state. While a loaded addon contributes slot sections every section is also stale
/// on <c>addons-changed</c>.
/// </summary>
public sealed class SearchViewRoute(SearchReader search, ViewModels models, IServerTexts texts, IItemKinds kinds, ViewDispatch dispatch) : IViewRoute
{
    public const string Route = "search";

    public const string FieldSection = "query";

    public string Pattern => Route;

    /// <summary>The search field of <c>search</c> and <c>discover</c>: drives <c>navigate</c> to <c>search</c> with <c>q</c>.</summary>
    public static ViewSection Field(IServerTexts texts, string language, string? query)
    {
        ArgumentNullException.ThrowIfNull(texts);
        var label = texts.Format(language, TextKeys.ViewSearch);
        var block = new Block
        {
            Type = "searchField",
            V = 1,
            Props = ValueMap.Of(
                ("name", "q"),
                ("label", label),
                ("placeholder", texts.Format(language, TextKeys.BrowseDiscoverSearch)),
                ("value", query ?? string.Empty),
                ("minLength", ItemSearch.MinQueryLength),
                ("maxLength", ItemSearch.MaxQueryLength)),
            Action = new NavigateAction { Route = Route, Replace = query is not null },
        };
        return ViewBlocks.Section(FieldSection, block);
    }

    public async Task<ViewDocument?> BuildAsync(ViewRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        var language = request.Language;
        var raw = request.QueryValue("q");
        var query = ItemSearch.ValidQuery(raw);
        var sections = new List<ViewSection> { Field(texts, language, query) };
        if (query is null)
        {
            sections.Add(ViewBlocks.Section("hint", ViewBlocks.Text(texts.Format(language, TextKeys.BrowseSearchHint), "secondary")));
            var hint = request.Document(texts.Format(language, TextKeys.ViewSearch), ViewKind.Page, sections);
            return dispatch.Views.AnyAddon(AddonContributes.Slots) ? ViewDispatch.StaleOnAddons(hint) : hint;
        }

        var limit = ItemSearch.Limit(null);
        var result = await search.ReadAsync(request.Viewer, query, limit, cancellationToken).ConfigureAwait(false);
        var source = SourceLink.For("search", SourceLink.WithQuery("search", SourceLink.Query(("q", query), ("limit", limit))));
        string[] staleOn = [ClientEventTypes.Item, ClientEventTypes.LibraryChanged];
        void Cards(string id, string titleKey, IReadOnlyList<ItemCard> cards)
        {
            if (cards.Count > 0)
                sections.Add(ViewBlocks.Section(id, ViewBlocks.ListOf("posterGrid", ViewBlocks.ItemCard()), texts.Format(language, titleKey), models.List("ItemCard", cards, source), staleOn));
        }

        Cards("movies", TextKeys.BrowseSearchMovies, [.. result.Items.Where(c => kinds.RoleOf(c.Kind) == ItemKindRole.Standalone)]);
        Cards("shows", TextKeys.BrowseSearchShows, [.. result.Items.Where(c => kinds.RoleOf(c.Kind) != ItemKindRole.Standalone)]);
        Cards("episodes", TextKeys.BrowseSearchEpisodes, result.Episodes);
        if (result.People.Count > 0)
        {
            sections.Add(ViewBlocks.Section("people", ViewBlocks.ListOf("hubRow", BrowseBlocks.Card("name")), texts.Format(language, TextKeys.BrowseSearchPeople),
                models.List("PersonHit", result.People, source), staleOn));
        }
        sections.AddRange(await dispatch.SlotAsync(request, ViewSlots.SearchResults, request, null, cancellationToken).ConfigureAwait(false));
        if (sections.Count == 1)
        {
            sections.Add(BrowseBlocks.EmptySection("empty", ViewBlocks.EmptyState(
                texts.Format(language, TextKeys.BrowseSearchNoResults, new Dictionary<string, object?> { ["query"] = query }))));
        }
        var document = request.Document(texts.Format(language, TextKeys.ViewSearch), ViewKind.Page, sections);
        return dispatch.Views.AnyAddon(AddonContributes.Slots) ? ViewDispatch.StaleOnAddons(document) : document;
    }
}
