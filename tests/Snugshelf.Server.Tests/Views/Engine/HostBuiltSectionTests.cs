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

    [Fact]
    public void The_web_page_an_addon_set_survives_and_a_host_mark_beside_it_goes()
    {
        const string Own = "https://example.org/own";
        var marked = new EngineAction { Engine = ViewEngines.AudioPlayer }.AddonWebPage(Own);
        var both = new EngineAction { Engine = ViewEngines.TrailerEmbed }.WebUrl(Page).StoreHidden().AddonWebPage(Own);
        Block Button(ViewAction action) => new() { Type = "button", V = 1, Action = action };

        var bar = new Block { Type = "actionBar", V = 1, Children = [Button(marked), Button(both)] };
        var document = Owned([new ViewSection { Id = "mine", Block = bar, Empty = Button(both) }], Button(both));

        var children = document.Sections[0].Block.Children!;
        Assert.Same(marked, children[0].Action);
        foreach (var action in (ViewAction[])[children[1].Action!, document.Sections[0].Empty!.Action!, document.Toolbar[0].Action!])
        {
            var marks = ViewAnnotations.Of(action)!;
            Assert.Equal((null, Own, false), (marks.WebUrl, marks.AddonWebPage!.AsString(), marks.StoreHidden));
        }
        Assert.Equal((Page, true), (ViewAnnotations.Of(both)!.WebUrl!.AsString(), ViewAnnotations.Of(both)!.StoreHidden));
    }

    [Fact]
    public void Inside_a_toggle_host_marks_go_and_the_web_page_of_the_addon_stays()
    {
        const string Own = "https://example.org/own";
        static CallAction Call(string method) => new() { Operation = "setWatched", Method = method, Url = "/api/v1/items/1/watched" };
        var toggle = new ToggleAction
        {
            Bind = "watched",
            On = Call("PUT").WebUrl(Page).AdminOnly(),
            Off = Call("DELETE").WebUrl(Page).AddonWebPage(Own),
        }.AddonWebPage(Own);
        var button = new Block { Type = "button", V = 1, Action = toggle };

        var owned = Assert.IsType<ToggleAction>(Owned([new ViewSection { Id = "mine", Block = button }]).Sections[0].Block.Action);

        Assert.Equal(toggle, owned);
        Assert.Null(ViewAnnotations.Of(owned.On));
        Assert.Equal((null, Own), (ViewAnnotations.Of(owned.Off)!.WebUrl, ViewAnnotations.Of(owned.Off)!.AddonWebPage!.AsString()));
        Assert.Equal(Own, ViewAnnotations.Of(owned)!.AddonWebPage!.AsString());
        Assert.True(ViewAnnotations.Of(toggle.On)!.AdminOnly);
    }
}
