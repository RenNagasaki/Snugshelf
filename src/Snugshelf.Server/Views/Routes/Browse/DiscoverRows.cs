using System.Text.Json.Nodes;
using ItemViewer = Snugshelf.Core.Items.ItemViewer;
using Snugshelf.Addons.Abstractions.Catalogue;
using Snugshelf.Addons.Abstractions.Views;
using Snugshelf.Core.Events;
using Snugshelf.Core.Items.Kinds;
using Snugshelf.Core.Metadata.Providers;
using Snugshelf.Metadata.Discover;
using Snugshelf.Server.Libraries;
using Snugshelf.Server.Localization;
using Snugshelf.Server.Views.Engine.Blocks;

namespace Snugshelf.Server.Views.Routes.Browse;

/// <summary>
/// Catalogue lists (D169 (6)) as <c>hubRow</c>s of <c>DiscoverEntry</c> cards over <c>discover</c> (first page inline, the
/// second as <c>next</c>), for <c>discover</c> and the library Stoebern tab. Lists are grouped per active provider (built-in
/// first, then addons in load order); only with more than one group each group starts with a heading of the provider's label. A
/// TMDB list keeps its section id <c>&lt;category&gt;-&lt;list&gt;</c> and its legacy source URL, every other list is
/// <c>&lt;provider&gt;-&lt;key&gt;</c> over <c>discover?provider=&amp;list=</c>. A list that cannot answer is left out; the card's
/// badge is the availability label (store policy through the enrichment). With an addon list every section is also stale
/// on <c>addons-changed</c>.
/// </summary>
public sealed class DiscoverRows(DiscoverService discover, ViewModels models, IServerTexts texts, CatalogueLabels labels,
    IMetadataProviderRegistry metadataProviders)
{
    /// <summary>The sub-route of the Stoebern tab, <c>library/{id}/browse</c>, for built-in and addon library types.</summary>
    public const string BrowseTab = "browse";

    /// <summary>
    /// The lists of the library Stoebern tab (D169 (6)): <c>library</c> lists of the catalogue providers in the library's
    /// effective metadata provider list whose library condition holds for its settings; the content kind filters only
    /// when the library type has one.
    /// </summary>
    public async Task<IReadOnlyList<DiscoverProviderLists>> ForLibraryAsync(LibraryView library, ContentKind? content, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(library);
        var listed = metadataProviders.EffectiveList(library.Type, library.Settings).Select(p => p.Id).ToHashSet(StringComparer.Ordinal);
        string? contentKind = content switch
        {
            ContentKind.Series => CatalogueContentKinds.Series,
            ContentKind.Movie => CatalogueContentKinds.Movie,
            _ => null,
        };
        var lists = await discover.ListsAsync(cancellationToken).ConfigureAwait(false);
        return Select([.. lists.Where(p => listed.Contains(p.ProviderId))],
            l => l.Places.Contains(CataloguePlaces.Library) && (contentKind is null || l.ContentKind == contentKind)
                && CatalogueContent.Passes(l.LibraryFilter, library.Settings));
    }

    /// <summary>The lists of <c>discover</c>: every <c>discover</c> list; the library condition applies only to the Stoebern tab.</summary>
    public async Task<IReadOnlyList<DiscoverProviderLists>> ForDiscoverAsync(CancellationToken cancellationToken) =>
        Select(await discover.ListsAsync(cancellationToken).ConfigureAwait(false), l => l.Places.Contains(CataloguePlaces.Discover));

    private static List<DiscoverProviderLists> Select(IReadOnlyList<DiscoverProviderLists> providers, Func<CatalogueList, bool> keep) =>
        [.. providers.Select(p => p with { Lists = [.. p.Lists.Where(keep)] }).Where(p => p.Lists.Count > 0)];

    /// <summary>The sections of the Stoebern tab: the rows of <paramref name="lists"/>, or one empty state when none answers.</summary>
    public async Task<IReadOnlyList<ViewSection>> LibraryRowsAsync(ItemViewer viewer, string language, IReadOnlyList<DiscoverProviderLists> lists,
        CancellationToken cancellationToken)
    {
        var rows = await BuildAsync(viewer, language, lists, withGroup: false, cancellationToken).ConfigureAwait(false);
        return rows.Count > 0 ? rows : [BrowseBlocks.EmptySection("unavailable", ViewBlocks.EmptyState(texts.Format(language, TextKeys.BrowseDiscoverUnavailable)))];
    }

    /// <summary>
    /// One section per list that answers with titles, in the order of <paramref name="groups"/>; with
    /// <paramref name="withGroup"/> the title carries the "&lt;group&gt;: &lt;list&gt;" prefix of a list with a group.
    /// </summary>
    public async Task<IReadOnlyList<ViewSection>> BuildAsync(ItemViewer viewer, string language, IReadOnlyList<DiscoverProviderLists> groups, bool withGroup,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(groups);
        var rows = groups.SelectMany(g => g.Lists.Select(l => (Group: g, List: l))).ToList();
        var pages = await Task.WhenAll(rows.Select(r => discover.ListAsync(viewer, r.Group.ProviderId, r.List.Key, 1, cancellationToken))).ConfigureAwait(false);
        IReadOnlyList<string> staleOn = groups.Any(g => g.AddonId is not null)
            ? [ClientEventTypes.RequestChanged, ClientEventTypes.LibraryChanged, ClientEventTypes.ItemState, ClientEventTypes.AddonsChanged]
            : [ClientEventTypes.RequestChanged, ClientEventTypes.LibraryChanged, ClientEventTypes.ItemState];
        var sections = new List<ViewSection>();
        DiscoverProviderLists? headed = null;
        foreach (var ((group, list), page) in rows.Zip(pages))
        {
            if (page.Value is not { Items.Count: > 0 } view)
                continue;
            if (groups.Count > 1 && !ReferenceEquals(headed, group))
            {
                headed = group;
                sections.Add(ViewBlocks.Section("provider-" + group.ProviderId,
                    ViewBlocks.Text(labels.Provider(language, group.ProviderId, group.AddonId), "headline"), staleOn: staleOn));
            }
            var (id, path) = DiscoverService.LegacyOf(group.ProviderId, list.Key) is { } legacy
                ? ($"{ViewBlocks.ApiName(legacy.Category)}-{ViewBlocks.ApiName(legacy.List)}", SourceLink.WithQuery("discover", SourceLink.Query(
                    ("category", ViewBlocks.ApiName(legacy.Category)), ("list", ViewBlocks.ApiName(legacy.List)), ("kind", ViewBlocks.ApiName(legacy.Kind)))))
                : ($"{group.ProviderId}-{list.Key.Replace('.', '-')}", SourceLink.WithQuery("discover", SourceLink.Query(("provider", group.ProviderId), ("list", list.Key))));
            var source = SourceLink.For("discover", path + "&page=1", view.TotalPages > 1 ? path + "&page=2" : null);
            var title = labels.List(language, group.ProviderId, group.AddonId, list.LabelKey);
            if (withGroup && list.GroupKey is { } groupKey)
            {
                var prefix = labels.Group(language, group.ProviderId, group.AddonId, groupKey);
                title = texts.Format(language, TextKeys.BrowseDiscoverRow, new Dictionary<string, object?> { ["category"] = prefix, ["list"] = title });
            }
            sections.Add(ViewBlocks.Section(
                id,
                ViewBlocks.ListOf("hubRow", ViewBlocks.ItemCard(extra: ValueMap.Of(("badge", PropValue.Bind("labels.availability"))))),
                title: title,
                data: models.List("DiscoverEntry", view.Items, source),
                staleOn: staleOn));
        }
        return sections;
    }
}
