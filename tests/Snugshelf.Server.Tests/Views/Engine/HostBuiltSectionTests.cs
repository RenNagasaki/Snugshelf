using Snugshelf.Addons.Abstractions.Views;
using Snugshelf.Server.Views.Engine;
using Snugshelf.Server.Views.Resolution;

namespace Snugshelf.Server.Tests.Views.Engine;

/// <summary>
/// Whose content the sections of an addon document are (contract 1.7.0): a section the host built stays the same object
/// with the host's marks, a changed copy of it or a section around its blocks belongs to the addon without them.
/// </summary>
public sealed class HostBuiltSectionTests
{
    private const string Addon = "org.example.tapes";
    private const string Page = "https://www.youtube.com/watch?v=abc";

    private static ViewSection Trailer()
    {
        var button = new Block
        {
            Type = "button",
            V = 1,
            Props = ValueMap.Of(("label", "Trailer")),
            Action = new EngineAction { Engine = ViewEngines.TrailerEmbed, Params = ValueMap.Of(("videoKey", "abc")) }.WebUrl(Page),
        };
        return new ViewSection { Id = "actions", Block = new Block { Type = "actionBar", V = 1, Children = [button] } }.HostBuilt();
    }

    private static ViewDocument Owned(ViewSection[] sections, params Block[] toolbar) =>
        ViewDispatch.Owned(new ViewDocument { Format = 1, Route = "item/x", Lang = "en", Kind = ViewKind.Page, Sections = sections, Toolbar = toolbar }, Addon);

    private static string? Owner(object node) => ViewAnnotations.Of(node)?.AddonOwner;

    private static string? WebPage(Block bar) => ViewAnnotations.Of(bar.Children![0].Action!)?.WebUrl?.AsString();

    [Fact]
    public void A_returned_host_section_stays_the_same_host_content()
    {
        var section = Trailer();

        var owned = Owned([section]).Sections[0];

        Assert.Same(section, owned);
        Assert.Null(Owner(owned));
        Assert.Equal(Page, WebPage(owned.Block));
    }

    [Fact]
    public void A_changed_copy_belongs_to_the_addon_and_the_original_next_to_it_keeps_its_marks()
    {
        var section = Trailer();

        var owned = Owned([section, section with { Title = "Mine" }]).Sections;

        Assert.Equal((null, Addon), (Owner(owned[0]), Owner(owned[1])));
        Assert.Equal((Page, null), (WebPage(owned[0].Block), WebPage(owned[1].Block)));
        Assert.Equal("Mine", owned[1].Title);
        Assert.Equal(section.Block.Children![0].Action, owned[1].Block.Children![0].Action);
    }

    [Fact]
    public void A_host_block_in_an_own_section_or_the_toolbar_loses_the_marks()
    {
        var section = Trailer();

        var document = Owned([new ViewSection { Id = "mine", Block = section.Block }], section.Block);

        Assert.Equal((Addon, Addon), (Owner(document.Sections[0]), Owner(document.Toolbar[0])));
        Assert.Equal((null, null), (WebPage(document.Sections[0].Block), WebPage(document.Toolbar[0])));
    }
}
