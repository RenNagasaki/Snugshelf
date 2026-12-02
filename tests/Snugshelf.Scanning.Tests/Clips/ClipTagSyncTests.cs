using Snugshelf.Core.Entities;
using Snugshelf.Scanning.Clips;

namespace Snugshelf.Scanning.Tests.Clips;

/// <summary>The one tag-source rule of scan and PUT (plan m6-clips "Tag sources").</summary>
public sealed class ClipTagSyncTests
{
    private static readonly IReadOnlySet<string> Derived = new HashSet<string>(["a", "b"], StringComparer.Ordinal);

    private static readonly (string, ClipTagSource)[] Existing =
    [
        ("a", ClipTagSource.Manual),
        ("c", ClipTagSource.Folder),
        ("d", ClipTagSource.Manual),
    ];

    [Fact]
    public void Scan_adds_derived_turns_manual_into_folder_deletes_stale_folder_and_keeps_other_manual()
    {
        var plan = ClipTagSync.Plan(Derived, Existing, null);

        Assert.Equal([("b", ClipTagSource.Folder)], plan.Add);
        Assert.Equal([("a", ClipTagSource.Folder)], plan.Change);
        Assert.Equal(["c"], plan.Delete);
        Assert.Equal(["a", "b", "d"], plan.Final);
        Assert.True(plan.TagSetChanged);
    }

    [Fact]
    public void Put_keeps_derived_as_folder_adds_requested_as_manual_and_drops_unrequested_manual()
    {
        var plan = ClipTagSync.Plan(Derived, Existing, new HashSet<string>(["d", "e", "b"], StringComparer.Ordinal));

        Assert.Equal([("b", ClipTagSource.Folder), ("e", ClipTagSource.Manual)], plan.Add);
        Assert.Equal([("a", ClipTagSource.Folder)], plan.Change);
        Assert.Equal(["c"], plan.Delete);
        Assert.Equal(["a", "b", "d", "e"], plan.Final);
    }

    [Fact]
    public void Put_with_no_requested_tags_deletes_every_manual_row_not_derived()
    {
        var existing = new[] { ("a", ClipTagSource.Folder), ("b", ClipTagSource.Folder), ("m", ClipTagSource.Manual), ("n", ClipTagSource.Manual) };

        var plan = ClipTagSync.Plan(Derived, existing, new HashSet<string>(StringComparer.Ordinal));

        Assert.Empty(plan.Add);
        Assert.Empty(plan.Change);
        Assert.Equal(["m", "n"], plan.Delete);
        Assert.Equal(["a", "b"], plan.Final);
    }

    [Fact]
    public void Only_a_source_change_is_no_tag_set_change()
    {
        var plan = ClipTagSync.Plan(Derived, [("a", ClipTagSource.Manual), ("b", ClipTagSource.Folder)], null);

        Assert.Equal([("a", ClipTagSource.Folder)], plan.Change);
        Assert.False(plan.TagSetChanged);
    }

    [Fact]
    public void Unchanged_rows_give_an_empty_plan()
    {
        var plan = ClipTagSync.Plan(Derived, [("a", ClipTagSource.Folder), ("b", ClipTagSource.Folder), ("x", ClipTagSource.Manual)], null);

        Assert.Empty(plan.Add);
        Assert.Empty(plan.Change);
        Assert.Empty(plan.Delete);
        Assert.False(plan.TagSetChanged);
    }

    [Fact]
    public void A_requested_tag_equal_to_a_derived_one_stays_folder_without_a_second_row()
    {
        var plan = ClipTagSync.Plan(Derived, [], new HashSet<string>(["a"], StringComparer.Ordinal));

        Assert.Equal([("a", ClipTagSource.Folder), ("b", ClipTagSource.Folder)], plan.Add);
        Assert.Equal(["a", "b"], plan.Final);
    }
}
