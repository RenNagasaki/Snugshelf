using Snugshelf.Addons.Abstractions.Views;
using Snugshelf.Core.Feeds;
using Snugshelf.Core.Libraries;
using Snugshelf.Integrations.Feeds.Follows;
using Snugshelf.Server.Addons.Loading;
using Snugshelf.Server.Addons.Registries;
using Snugshelf.Server.Localization;
using Snugshelf.Server.Views.Enrichment;
using Snugshelf.Server.Views.Engine;
using Snugshelf.Server.Views.Engine.Blocks;
using Snugshelf.Server.Views.Routes;
using Snugshelf.Server.Views.Routes.Other;

namespace Snugshelf.Server.Views.Kinds.Feeds;

/// <summary>
/// The core feed view (contract 1.6.0, decisions 7, 14 and 19 of plan m8-ext-import-feeds): <c>library/{id}</c> of a
/// library whose type a feed source of this start serves and that has no library view of its own. The caller's follows as
/// a <c>hubRow</c> over <c>listFeedFollows</c>, the entries of the followed sources as a <c>posterGrid</c> over
/// <c>listFeedEntries</c>, each card opening <c>feed-entry/{entryId}</c> (<c>view.route</c>) with its watched toggle over
/// <c>view.actions.watched</c>/<c>unwatched</c>; without follows one <c>emptyState</c>. No sub-routes. Every section is
/// also stale on <c>addons-changed</c> (a follow's <c>available</c> follows its addon).
/// </summary>
public sealed class FeedLibraryViewBuilder(IFeedFollowService feeds, ViewModels models, IServerTexts texts) : LibraryViewContributor
{
    public const string FollowsSection = "follows";
    public const string EntriesSection = "entries";
    public const string EmptySection = "empty";

    public static readonly ViewContribution Contribution = new(null, typeof(FeedLibraryViewBuilder), "core feed view");

    /// <summary>
    /// The feed view for a library of <paramref name="type"/>, <c>null</c> otherwise: a type that is available (built in, or
    /// its addon serves library types now) and that a feed source registered at this start serves, available or not, so
    /// entries and states stay readable while the source's addon is off (ADDONS.md 9.2).
    /// </summary>
    public static ViewContribution? For(ILibraryTypeHandler? type, AddonAvailabilitySnapshot addons, IFeedSourceRegistry registry)
    {
        ArgumentNullException.ThrowIfNull(addons);
        ArgumentNullException.ThrowIfNull(registry);
        if (type is null || (type.AddonId is { } owner && !addons.Has(owner, AddonContributes.LibraryTypes)))
            return null;
        return registry.All.Any(s => s.Serves(type.LibraryType)) ? Contribution : null;
    }

    public override async Task<ViewDocument?> BuildAsync(LibraryViewRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (request.SubRoute is not null)
            return null;
        var (view, library) = (request.View, request.Library);
        var follows = await feeds.ListFollowsAsync(view.Viewer, library.Id, cancellationToken).ConfigureAwait(false);
        if (follows.Value is not { } list)
            return null;
        if (list.Items.Count == 0)
        {
            var empty = ViewBlocks.EmptyState(Text(view, TextKeys.FeedsEmptyTitle), Text(view, TextKeys.FeedsEmptyText));
            return ViewDispatch.StaleOnAddons(view.Document(library.Name, ViewKind.Page, [ViewBlocks.Section(EmptySection, empty)]));
        }
        var entries = await feeds.ListEntriesAsync(view.Viewer, library.Id, null, cancellationToken).ConfigureAwait(false);
        if (entries.Value is not { } page)
            return null;
        return ViewDispatch.StaleOnAddons(view.Document(library.Name, ViewKind.Page, [Follows(view, library.Id, list), Entries(view, library.Id, page)]));
    }

    private string Text(ViewRequest view, string key) => texts.Format(view.Language, key);

    private ViewSection Follows(ViewRequest view, Guid libraryId, FeedFollowList follows)
    {
        var tile = new Block
        {
            Type = "itemCard",
            V = 1,
            Props = ValueMap.Of(("title", PropValue.Bind("title")), ("image", PropValue.Bind("view.poster")), ("style", "square")),
        };
        return ViewBlocks.Section(
            FollowsSection,
            ViewBlocks.ListOf("hubRow", tile),
            title: Text(view, TextKeys.FeedsFollows),
            data: models.List(EnrichedModels.FeedFollowView, follows.Items, SourceLink.For("listFeedFollows", $"libraries/{libraryId}/feeds")));
    }

    private ViewSection Entries(ViewRequest view, Guid libraryId, FeedEntryPage page)
    {
        var model = EnrichedModels.FeedEntryView;
        var path = $"libraries/{libraryId}/feeds/entries";
        var next = page.NextCursor is { } cursor ? SourceLink.WithQuery(path, SourceLink.Query(("cursor", cursor))) : null;
        var card = new Block
        {
            Type = "itemCard",
            V = 1,
            Props = ValueMap.Of(
                ("title", PropValue.Bind("title")),
                ("subtitle", PropValue.Bind("labels.subtitle")),
                ("image", PropValue.Bind("view.poster")),
                ("watched", PropValue.Bind("watched")),
                ("style", "landscape")),
            Action = new NavigateAction { Route = PropValue.Bind(ViewBlocks.RouteBinding) },
        };
        var watched = ViewBlocks.Button(Text(view, TextKeys.ViewItemsWatched), new ToggleAction
        {
            Bind = "watched",
            On = EntryActions.Call(model, ModelActions.Watched, null, null, "watched"),
            Off = EntryActions.Call(model, ModelActions.Unwatched, null, null, "watched"),
        }, icon: "check", style: "plain");
        return ViewBlocks.Section(
            EntriesSection,
            ViewBlocks.ListOf("posterGrid", OtherBlocks.Stack("vertical", [card, watched])),
            title: Text(view, TextKeys.FeedsEntries),
            data: models.List(model, page.Items, SourceLink.For("listFeedEntries", path, next)),
            empty: ViewBlocks.EmptyState(Text(view, TextKeys.FeedsEntriesNone)));
    }
}
