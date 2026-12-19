using System.Text.Json.Nodes;
using Snugshelf.Addons.Abstractions.Views;
using Snugshelf.Core.Events;
using Snugshelf.Core.Users;
using Snugshelf.Server.Localization;
using Snugshelf.Server.Users;
using Snugshelf.Server.Views.Enrichment;
using Snugshelf.Server.Views.Engine;
using Snugshelf.Server.Views.Engine.Blocks;

namespace Snugshelf.Server.Views.Routes.Other;

/// <summary>
/// <c>settings/sections</c> (VIEWS.md 8.2, D154): the home shelves (Faecher) as a <c>sortableList</c>, one row per known
/// shelf with show or hide and move buttons; every button calls <c>setOwnHomeShelves</c> with the whole new list
/// (unknown stored keys included, so they survive). Source: <c>getOwnHomeShelves</c>; stale on <c>home-shelves</c>.
/// </summary>
public sealed class SettingsSectionsViewRoute(UserAdminService users, IServerTexts texts) : IViewRoute
{
    public const string Key = "sections";
    public const string ShelvesSection = "shelves";

    private static readonly IReadOnlyDictionary<string, (string Label, string Hint)> Known = new Dictionary<string, (string, string)>(StringComparer.Ordinal)
    {
        ["featured"] = (TextKeys.OtherShelfFeatured, TextKeys.OtherShelfFeaturedHint),
        ["continue-watching"] = (TextKeys.OtherShelfContinueWatching, TextKeys.OtherShelfContinueWatchingHint),
        ["recommendations"] = (TextKeys.OtherShelfRecommendations, TextKeys.OtherShelfRecommendationsHint),
        ["recently-added"] = (TextKeys.OtherShelfRecentlyAdded, TextKeys.OtherShelfRecentlyAddedHint),
        ["surprise"] = (TextKeys.OtherShelfSurprise, TextKeys.OtherShelfSurpriseHint),
        ["next-up"] = (TextKeys.OtherShelfNextUp, TextKeys.OtherShelfNextUpHint),
        ["watchlist"] = (TextKeys.OtherShelfWatchlist, TextKeys.OtherShelfWatchlistHint),
        ["soon-deleted"] = (TextKeys.OtherShelfSoonDeleted, TextKeys.OtherShelfSoonDeletedHint),
    };

    public string Pattern => "settings/sections";

    public async Task<ViewDocument?> BuildAsync(ViewRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (await users.GetOwnHomeShelvesAsync(request.UserId, cancellationToken).ConfigureAwait(false) is not { } view)
            return null;
        var language = request.Language;
        string Text(string key, IReadOnlyDictionary<string, object?>? arguments = null) => texts.Format(language, key, arguments);
        var shelves = view.Shelves;

        var rows = new List<Block>();
        for (var i = 0; i < shelves.Count; i++)
        {
            var shelf = shelves[i];
            if (!Known.TryGetValue(shelf.Key, out var keys))
                continue;
            var label = Text(keys.Label);
            var arguments = new Dictionary<string, object?> { ["label"] = label };
            var switched = shelves.Select(s => s.Key == shelf.Key ? s with { On = !s.On } : s).ToList();
            var buttons = new List<Block>
            {
                ViewBlocks.Button(Text(shelf.On ? TextKeys.OtherShelfHide : TextKeys.OtherShelfShow, arguments), Set(switched), style: "secondary"),
            };
            buttons.AddRange(SortableRows.MoveButtons(texts, language, label, shelves, i, Set));
            var state = Text(shelf.On ? TextKeys.OtherShelfShown : TextKeys.OtherShelfHidden);
            rows.Add(OtherBlocks.Row(label, Text(keys.Hint) + LabelSet.Separator + state, buttons));
        }

        var list = OtherBlocks.List("sortableList", rows) with { Props = ValueMap.Of(("label", Text(TextKeys.OtherSettingsTabSections))) };
        return SettingsTabs.Document(request, texts, Key,
        [
            ViewBlocks.Section(ShelvesSection, OtherBlocks.Stack("vertical", [ViewBlocks.Text(Text(TextKeys.OtherShelvesLead), "secondary"), list]),
                staleOn: [ClientEventTypes.HomeShelves]),
        ]);

        CallAction Set(IReadOnlyList<HomeShelf> order) =>
            OtherBlocks.Call("setOwnHomeShelves", "PUT", "users/me/home-shelves",
                ValueMap.Of(("shelves", SortableRows.Array(order, s => new JsonObject { ["key"] = s.Key, ["on"] = s.On }))),
                OtherBlocks.Refresh(ShelvesSection));
    }
}
