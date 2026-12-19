using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Snugshelf.Addons.Abstractions.Views;
using Snugshelf.Core.Events;
using Snugshelf.Core.Items.Kinds;
using Snugshelf.Data;
using Snugshelf.Metadata.Home;
using Snugshelf.Server.Libraries;
using Snugshelf.Server.Localization;
using Snugshelf.Server.Users;
using Snugshelf.Server.Views.Engine;
using Snugshelf.Server.Views.Engine.Blocks;

namespace Snugshelf.Server.Views.Routes.Other;

/// <summary>
/// <c>settings/home</c> (VIEWS.md 8.3, D152): the carousel of "For you", newest or random, and the shelves a random
/// carousel draws from (only shelves the user sees and the carousel can use), submitted to <c>setOwnHomeCarousel</c>.
/// Sources: <c>getOwnUser</c> (<c>homeCarousel</c>), <c>listLibraries</c>; stale on <c>home-carousel</c>.
/// </summary>
public sealed class SettingsHomeViewRoute(
    UserAdminService users,
    LibraryService libraries,
    IDbContextFactory<SnugshelfDbContext> contexts,
    IServerTexts texts,
    IItemKinds kinds) : IViewRoute
{
    public const string Key = "home";
    public const string CarouselSection = "carousel";

    public string Pattern => "settings/home";

    public async Task<ViewDocument?> BuildAsync(ViewRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (await users.GetOwnAsync(request.UserId, request.Viewer, cancellationToken).ConfigureAwait(false) is not { } user)
            return null;
        List<Guid> selectable;
        await using (var db = await contexts.CreateDbContextAsync(cancellationToken).ConfigureAwait(false))
            selectable = await RecentlyAddedHub.VisibleLibrariesAsync(db, kinds, request.Viewer, cancellationToken).ConfigureAwait(false);
        var shelves = (await libraries.ListAsync(request.UserId, request.IsAdmin, cancellationToken).ConfigureAwait(false))
            .Where(l => selectable.Contains(l.Id))
            .Select(l => ((string?)l.Id.ToString(), l.Name))
            .ToList();
        var language = request.Language;
        string Text(string key) => texts.Format(language, key);
        var choice = user.HomeCarousel ?? new HomeCarouselChoice(HomeCarouselModes.Newest, []);

        var fields = new List<Block>
        {
            OtherBlocks.Field("select", "mode", Text(TextKeys.OtherHomeMode), options:
            [
                (HomeCarouselModes.Newest, Text(TextKeys.OtherHomeNewest)),
                (HomeCarouselModes.Random, Text(TextKeys.OtherHomeRandom)),
            ]),
        };
        if (shelves.Count > 0)
            fields.Add(OtherBlocks.Field("multiSelect", "libraryIds", Text(TextKeys.OtherHomeShelves), help: Text(TextKeys.OtherHomeShelvesHelp), options: shelves));
        var form = OtherBlocks.Form(
            fields,
            new JsonObject { ["mode"] = choice.Mode, ["libraryIds"] = OtherBlocks.Strings(choice.LibraryIds.Select(id => id.ToString())) },
            OtherBlocks.Submit("setOwnHomeCarousel", "PUT", "users/me/home-carousel", new ToastThen { Text = Text(TextKeys.OtherSaved) }),
            Text(TextKeys.OtherHomeTitle));

        return SettingsTabs.Document(request, texts, Key,
        [
            ViewBlocks.Section(CarouselSection, form, Text(TextKeys.OtherHomeTitle), staleOn: [ClientEventTypes.HomeCarousel, ClientEventTypes.LibraryChanged]),
        ]);
    }
}
