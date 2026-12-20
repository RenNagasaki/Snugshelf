using Snugshelf.Addons.Abstractions.ViewContributions;
using Snugshelf.Addons.Abstractions.Views;
using Snugshelf.Server.Views.Engine;

namespace Snugshelf.Server.Tests.Views.Engine;

/// <summary>
/// Where the item slot sections land (D168 (2)): behind their anchor section, each falling back to the slot before it
/// when the anchor is missing, the first to the top, <c>item.end</c> always last; a view without slot sections stays
/// the same object.
/// </summary>
public sealed class ItemSlotPlacementTests
{
    private static ViewSection Section(string id) => new() { Id = id, Block = new Block { Type = "text", V = 1 } };

    private static ViewDocument Document(params string[] ids) =>
        new() { Format = 1, Route = "item/x", Lang = "en", Title = "x", Kind = ViewKind.Page, Sections = [.. ids.Select(Section)] };

    private static Dictionary<string, IReadOnlyList<ViewSection>> Slots(bool header = true, bool actions = true, bool children = true, bool end = true) =>
        new()
        {
            [ViewSlots.ItemAfterHeader] = header ? [Section("a:header")] : [],
            [ViewSlots.ItemAfterActions] = actions ? [Section("a:actions"), Section("b:actions")] : [],
            [ViewSlots.ItemAfterChildren] = children ? [Section("a:children")] : [],
            [ViewSlots.ItemEnd] = end ? [Section("a:end")] : [],
        };

    private static List<string> Ids(ViewDocument document) => [.. document.Sections.Select(s => s.Id)];

    [Fact]
    public void Every_slot_lands_behind_its_anchor()
    {
        var placed = ViewDispatch.PlaceItemSlots(Document("header", "actions", "versions", "episodes", "cast"), Slots());

        Assert.Equal(["header", "a:header", "actions", "a:actions", "b:actions", "versions", "episodes", "a:children", "cast", "a:end"], Ids(placed));
    }

    [Fact]
    public void Missing_anchors_fall_back_to_the_slot_before_them_and_the_first_to_the_top()
    {
        var placed = ViewDispatch.PlaceItemSlots(Document("details", "notes"), Slots());

        Assert.Equal(["a:header", "a:actions", "b:actions", "a:children", "details", "notes", "a:end"], Ids(placed));
    }

    [Fact]
    public void Children_without_an_actions_section_follow_the_header()
    {
        var placed = ViewDispatch.PlaceItemSlots(Document("header", "children"), Slots(header: false));

        Assert.Equal(["header", "a:actions", "b:actions", "children", "a:children", "a:end"], Ids(placed));
    }

    [Fact]
    public void Without_slot_sections_the_document_is_returned_unchanged()
    {
        var document = Document("header", "actions");

        Assert.Same(document, ViewDispatch.PlaceItemSlots(document, Slots(false, false, false, false)));
    }
}
