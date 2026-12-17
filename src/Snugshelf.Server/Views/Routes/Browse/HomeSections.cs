using Microsoft.EntityFrameworkCore;
using Snugshelf.Addons.Abstractions.Views;
using Snugshelf.Core.Events;
using Snugshelf.Data;
using Snugshelf.Data.Home;
using Snugshelf.Server.Api;
using Snugshelf.Server.Libraries;
using Snugshelf.Server.Localization;
using Snugshelf.Server.Users;
using Snugshelf.Server.Views.Engine;
using Snugshelf.Server.Views.Engine.Blocks;
using Snugshelf.Server.Views.Resolution;

namespace Snugshelf.Server.Views.Routes.Browse;

/// <summary>
/// The sections of <c>home</c> and of the library Start tab (VIEWS.md 8.2): the hubs of <c>getHome</c> (with
/// <c>seed</c>, and <c>libraryId</c> on the Start tab) ordered and switched by the user's home shelves
/// (<see cref="HomeShelfRules"/>): <c>featured</c> as <c>hero</c>, every other hub as a <c>hubRow</c>,
/// <c>recently-added</c> once per library, <c>recommendations</c> from <c>listRecommendations</c>, <c>surprise</c> as
/// a compact section with its hint and the "Surprise me" button. Hubs of keys the shelves do not know
/// (<c>unwatched</c>, addon hubs) follow in server order unless the list switches their key off.
/// </summary>
public sealed class HomeSections(
    HomeHubReader hubs,
    RecommendationReader recommendations,
    LibraryService libraries,
    IDbContextFactory<SnugshelfDbContext> contexts,
    IHomeSeedSource seeds,
    ViewModels models,
    IServerTexts texts)
{
    public const string Featured = "featured";
    public const string ContinueWatching = "continue-watching";
    public const string Recommendations = "recommendations";
    public const string RecentlyAdded = "recently-added";
    public const string Surprise = "surprise";
    public const string Unwatched = "unwatched";

    private static readonly string[] Common = [ClientEventTypes.HomeShelves, ClientEventTypes.UserBlocks];

    /// <summary>The sections, or none when nothing is on the shelves.</summary>
    public async Task<IReadOnlyList<ViewSection>> BuildAsync(ViewRequest request, Guid? libraryId, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        var seed = BrowseBlocks.Int(request.QueryValue("seed")) ?? seeds.Next();
        var home = await hubs.ReadAsync(request.Viewer, seed, libraryId, request.Language, cancellationToken).ConfigureAwait(false);
        var shelves = await ShelvesAsync(request.UserId, cancellationToken).ConfigureAwait(false);
        var source = SourceLink.For("getHome", SourceLink.WithQuery("home", SourceLink.Query(("seed", seed), ("libraryId", libraryId))));
        var names = (await libraries.ListAsync(request.UserId, request.IsAdmin, cancellationToken).ConfigureAwait(false)).ToDictionary(l => l.Id, l => l.Name);
        string Text(string key) => texts.Format(request.Language, key);

        var sections = new List<ViewSection>();
        foreach (var shelf in shelves.Where(s => s.On))
        {
            switch (shelf.Key)
            {
                case Featured:
                    sections.AddRange(home.Hubs.Where(h => h.Key == Featured).Take(1).Select(h => Hub(
                        Featured, null, h, source, ViewBlocks.ListOf("hero", ViewBlocks.ItemCard("backdrop"), h.Mode is { } mode ? ValueMap.Of(("mode", mode)) : null),
                        [ClientEventTypes.Item, ClientEventTypes.HomeCarousel])));
                    break;
                case ContinueWatching:
                    sections.AddRange(home.Hubs.Where(h => h.Key == ContinueWatching).Take(1).Select(h => Hub(
                        ContinueWatching, Text(TextKeys.BrowseHubContinueWatching), h, source, ViewBlocks.ListOf("hubRow", ResumeCard(), ValueMap.Of(("style", "landscape"))),
                        [ClientEventTypes.ItemState, ClientEventTypes.Progress])));
                    break;
                case RecentlyAdded:
                    sections.AddRange(home.Hubs.Where(h => h.Key == RecentlyAdded && h.LibraryId is { } id && names.ContainsKey(id)).Select(h => Hub(
                        $"{RecentlyAdded}-{h.LibraryId}",
                        texts.Format(request.Language, TextKeys.BrowseHubRecentlyAdded, new Dictionary<string, object?> { ["library"] = names[h.LibraryId!.Value] }),
                        h, source, Row(), [$"{ClientEventTypes.LibraryChanged}:{h.LibraryId}", ClientEventTypes.ItemState])));
                    break;
                case Recommendations:
                    if (await RecommendationsAsync(request, libraryId, cancellationToken).ConfigureAwait(false) is { } recommended)
                        sections.Add(recommended);
                    break;
                case Surprise:
                    sections.Add(SurpriseSection(request.Language, seed, libraryId));
                    break;
                default:
                    if (HomeShelfRules.KnownKeys.Contains(shelf.Key) && HubTitle(shelf.Key) is { } titleKey)
                    {
                        sections.AddRange(home.Hubs.Where(h => h.Key == shelf.Key).Take(1).Select(h => Hub(
                            shelf.Key, Text(titleKey), h, source, Row(), [ClientEventTypes.ItemState, ClientEventTypes.Item])));
                    }
                    break;
            }
        }

        var switchedOff = shelves.Where(s => !s.On).Select(s => s.Key).ToHashSet(StringComparer.Ordinal);
        foreach (var hub in home.Hubs.Where(h => !HomeShelfRules.KnownKeys.Contains(h.Key) && !switchedOff.Contains(h.Key)))
        {
            var title = hub.Key == Unwatched ? Text(TextKeys.BrowseHubUnwatched) : hub.Title;
            sections.Add(Hub(hub.Key, title, hub, source, Row(), [ClientEventTypes.ItemState, ClientEventTypes.Item]));
        }
        return sections;
    }

    private static string? HubTitle(string key) => key switch
    {
        "next-up" => TextKeys.BrowseHubNextUp,
        "watchlist" => TextKeys.BrowseHubWatchlist,
        "soon-deleted" => TextKeys.BrowseHubSoonDeleted,
        _ => null,
    };

    private static Block Row() => ViewBlocks.ListOf("hubRow", ViewBlocks.ItemCard());

    private static Block ResumeCard() =>
        ViewBlocks.ItemCard(
            "landscape",
            ValueMap.Of(("progress", PropValue.Bind("view.progress"))),
            new EngineAction { Engine = ViewEngines.VideoPlayer, Params = ValueMap.Of(("itemId", PropValue.Bind("id")), ("resume", true)) });

    private ViewSection Hub(string id, string? title, HomeHubView hub, DataSource source, Block block, IReadOnlyList<string> staleOn) =>
        ViewBlocks.Section(id, block, title: title, data: models.List("ItemCard", hub.Items, source), staleOn: [.. staleOn, .. Common]);

    private async Task<ViewSection?> RecommendationsAsync(ViewRequest request, Guid? libraryId, CancellationToken cancellationToken)
    {
        var entries = await recommendations.ReadAsync(request.Viewer, libraryId, cancellationToken).ConfigureAwait(false);
        if (entries.Count == 0)
            return null;
        var card = BrowseBlocks.Card("labels.title", ValueMap.Of(("badge", PropValue.Bind("from.name"))));
        return ViewBlocks.Section(
            Recommendations,
            ViewBlocks.ListOf("hubRow", card),
            title: texts.Format(request.Language, TextKeys.BrowseHubRecommendations),
            data: models.List("RecommendationView", entries, SourceLink.For("listRecommendations",
                SourceLink.WithQuery("recommendations", SourceLink.Query(("libraryId", libraryId))))),
            staleOn: [ClientEventTypes.Notification, .. Common]);
    }

    private ViewSection SurpriseSection(string language, int seed, Guid? libraryId)
    {
        var label = texts.Format(language, TextKeys.BrowseSurpriseTitle);
        var button = ViewBlocks.Button(label, new NavigateAction { Route = BrowseBlocks.Route(SurpriseViewRoute.Route, ("seed", seed), ("libraryId", libraryId)) }, style: "primary");
        var block = new Block
        {
            Type = "stack",
            V = 1,
            Props = ValueMap.Of(("axis", "vertical")),
            Children = [ViewBlocks.Text(texts.Format(language, TextKeys.BrowseSurpriseHint), "secondary"), button],
        };
        return ViewBlocks.Section(Surprise, block, title: label, staleOn: Common);
    }

    private async Task<IReadOnlyList<Core.Users.HomeShelf>> ShelvesAsync(Guid userId, CancellationToken cancellationToken)
    {
        await using var db = await contexts.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        var stored = await db.Users.AsNoTracking().Where(u => u.Id == userId).Select(u => u.Sections).SingleOrDefaultAsync(cancellationToken).ConfigureAwait(false);
        return HomeShelfRules.Resolve(HomeShelfRules.Read(stored)).Shelves;
    }
}
