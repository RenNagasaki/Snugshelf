using System.Text.Json.Nodes;
using Snugshelf.Addons.Abstractions;
using Snugshelf.Addons.Abstractions.Building;
using Snugshelf.Addons.Abstractions.ViewContributions;
using Snugshelf.Addons.Abstractions.Views;

namespace Snugshelf.IntegrationTests.Views.Sections;

/// <summary>
/// A small addon on contract 1.8.0: the item view of <c>tape</c> marks engine actions with web pages through
/// <see cref="IViewLinks"/>, next to the host's action section and actions copied out of it.
/// </summary>
public sealed class WebPageCaseAddon : IAddon
{
    public const string ListenPage = "https://example.org/listen/1";
    public const string OwnTrailerPage = "https://example.org/trailer/1";

    public void Configure(IAddonBuilder builder)
    {
        builder.AddLibraryType<TapesType>(SectionCaseAddon.Type);
        builder.AddItemView<WebPageView>(SectionCaseAddon.Kind);
    }
}

public sealed class WebPageView(IItemSections items, IViewLinks links) : IViewContributor
{
    public async Task<ViewDocument?> BuildAsync(AddonViewRequest request, CancellationToken cancellationToken)
    {
        if (await items.OpenAsync(request, cancellationToken) is not { } page || request.Id() is not { } id)
            return null;
        var actions = await page.ActionsAsync(new ItemActionOptions { Trailer = true }, cancellationToken);
        var trailer = actions!.Block.Children!.Select(b => b.Action).OfType<EngineAction>().Single();
        var listen = new EngineAction { Engine = "audio-player", Params = ValueMap.Of(("itemId", id.ToString())) };
        var own = new Block
        {
            Type = "stack",
            V = 1,
            Children =
            [
                Button("Marked", links.WithWebPage(listen, WebPageCaseAddon.ListenPage)),
                Button("Unmarked", listen),
                Button("Copied", trailer),
                Button("Remarked", links.WithWebPage(trailer, WebPageCaseAddon.OwnTrailerPage)),
                Button("Bound outside", links.WithWebPage(listen, PropValue.Bind("page"))),
                Button("Account", new OpenUrlAction { Url = links.GetWebUiUrl("/account") }),
            ],
        };
        var entry = Button("Play", links.WithWebPage(listen with { Params = ValueMap.Of(("itemId", PropValue.Bind("id"))) }, PropValue.Bind("page")));
        var tracks = new SectionData
        {
            Model = "Track",
            Items = [new JsonObject { ["id"] = "1", ["page"] = "https://example.org/track/1" }, new JsonObject { ["id"] = "2" }],
        };
        return request.Document("Tape", ViewKind.Page,
            [
                actions,
                new ViewSection { Id = "own", Block = own },
                new ViewSection { Id = "tracks", Block = new Block { Type = "list", V = 1, Item = entry }, Data = tracks },
            ],
            [Button("Toolbar", links.WithWebPage(listen, WebPageCaseAddon.ListenPage))]);
    }

    private static Block Button(string label, ViewAction action) =>
        new() { Type = "button", V = 1, Props = ValueMap.Of(("label", label)), Action = action, A11y = new BlockA11y { Label = label } };
}
