using Snugshelf.Addons.Abstractions.Views;
using Snugshelf.Server.Views.Catalogue;

namespace Snugshelf.Server.Views.Resolution;

/// <summary>
/// The block catalogue, version 1, of VIEWS.md 6.6: the mandatory primitives (bindable props in italics there) and
/// every semantic block with the props the covered views bind and its fallback (<see cref="BlockFallbacks"/>). Every
/// type renders version 1 only; every fallback chain ends in <see cref="MandatoryPrimitives"/>.
/// </summary>
public static class BlockCatalogueV1
{
    private static readonly IReadOnlyList<int> V1 = [1];

    private static readonly Dictionary<string, string[]> PrimitiveBindable = new(StringComparer.Ordinal)
    {
        ["text"] = ["text"],
        ["image"] = ["url", "placeholder"],
        ["button"] = ["label"],
        ["badge"] = ["text"],
        ["progress"] = ["value"],
    };

    private static readonly HashSet<string> PrimitiveContainers = new(StringComparer.Ordinal) { "stack", "scroll", "list", "grid" };

    public static BlockCatalogue Catalogue { get; } = new(
    [
        .. MandatoryPrimitives.Types.Select(type => new BlockDefinition(
            type,
            V1,
            Bindable(PrimitiveBindable.GetValueOrDefault(type) ?? []),
            PrimitiveContainers.Contains(type),
            null,
            null)),
        Semantic("navigation", "list", BlockFallbacks.Navigation, container: true),
        Semantic("tabs", "stack", BlockFallbacks.Tabs),
        Semantic("hero", "hubRow", BlockFallbacks.Hero, container: true),
        Semantic("hubRow", "list", BlockFallbacks.HubRow, container: true),
        Semantic("itemCard", "stack", BlockFallbacks.ItemCard, bindable: ["title", "subtitle", "image", "progress", "watched", "badge"]),
        Semantic("posterGrid", "grid", BlockFallbacks.PosterGrid, container: true),
        Semantic("filterBar", "stack", BlockFallbacks.FilterBar),
        Semantic("detailHeader", "stack", BlockFallbacks.DetailHeader, bindable: ["title", "subtitle", "meta", "overview", "poster", "backdrop", "progress", "caption"]),
        Semantic("actionBar", "stack", BlockFallbacks.ActionBar, container: true),
        Semantic("versionPicker", "select", BlockFallbacks.VersionPicker),
        Semantic("seasonPicker", "tabs", BlockFallbacks.SeasonPicker),
        Semantic("episodeList", "list", BlockFallbacks.EpisodeList),
        Semantic("castRow", "hubRow", BlockFallbacks.CastRow),
        Semantic("reviewList", "list", BlockFallbacks.ReviewList),
        Semantic("ratingControl", "select", BlockFallbacks.RatingControl),
        Semantic("searchField", "textField", BlockFallbacks.SearchField),
        Semantic("personHeader", "detailHeader", BlockFallbacks.PersonHeader, bindable: ["name", "photo", "knownFor", "biography"]),
        Semantic("requestCard", "itemCard", BlockFallbacks.RequestCard, bindable: ["title", "status", "quality", "poster", "progress"]),
        Semantic("requestForm", "form", BlockFallbacks.RequestForm),
        Semantic("notificationItem", "stack", BlockFallbacks.NotificationItem, bindable: ["text", "time"]),
        Semantic("guideGrid", "list", BlockFallbacks.GuideGrid),
        Semantic("channelTile", "stack", BlockFallbacks.ChannelTile, bindable: ["logo", "name", "program", "progress"]),
        Semantic("playlistRow", "list", BlockFallbacks.PlaylistRow, container: true),
        Semantic("historyRow", "stack", BlockFallbacks.HistoryRow, bindable: ["title", "subtitle", "time"]),
        Semantic("languagePicker", "select", BlockFallbacks.LanguagePicker),
        Semantic("sortableList", "list", BlockFallbacks.SortableList, container: true),
        Semantic("settingsGroup", "stack", BlockFallbacks.SettingsGroup, container: true),
        Semantic("emptyState", "stack", BlockFallbacks.EmptyState),
        Semantic("qrSignIn", "form", BlockFallbacks.QrSignIn),
    ]);

    private static BlockDefinition Semantic(string type, string fallbackType, Func<Block, Block> fallback, bool container = false, string[]? bindable = null) =>
        new(type, V1, Bindable(bindable ?? []), container, fallbackType, fallback);

    private static HashSet<string> Bindable(string[] props) => new(props, StringComparer.Ordinal);
}
