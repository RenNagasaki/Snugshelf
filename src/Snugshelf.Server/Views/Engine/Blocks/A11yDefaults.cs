using Snugshelf.Addons.Abstractions.Views;
using Snugshelf.Core.Events;
using Snugshelf.Server.Views.Resolution;

namespace Snugshelf.Server.Views.Engine.Blocks;

/// <summary>
/// Defaults the engine applies to every built document before resolving it (VIEWS.md 4.6, 4.7):
/// <list type="bullet">
/// <item>an actionable or icon-only block without <c>a11y.label</c> takes its literal <c>label</c>, <c>title</c> or
/// <c>text</c> prop as its accessible name;</item>
/// <item>an <c>image</c> without a label is marked decorative;</item>
/// <item>every section's <c>staleOn</c> includes <c>user-language</c> (every text is in the user's language).</item>
/// </list>
/// Server marks (<see cref="ViewAnnotations"/>) stay on every rebuilt node.
/// </summary>
public static class A11yDefaults
{
    private static readonly string[] NameProps = ["label", "title", "text"];

    public static ViewDocument Apply(ViewDocument document)
    {
        ArgumentNullException.ThrowIfNull(document);
        return document with { Sections = [.. document.Sections.Select(Apply)], Toolbar = [.. document.Toolbar.Select(Apply)] };
    }

    public static ViewSection Apply(ViewSection section)
    {
        ArgumentNullException.ThrowIfNull(section);
        var staleOn = section.StaleOn ?? [];
        if (!staleOn.Contains(ClientEventTypes.UserLanguage, StringComparer.Ordinal))
            staleOn = [.. staleOn, ClientEventTypes.UserLanguage];
        return ViewAnnotations.CopyFrom(
            section with { Block = Apply(section.Block), Empty = section.Empty is null ? null : Apply(section.Empty), StaleOn = staleOn },
            section);
    }

    public static Block Apply(Block block)
    {
        ArgumentNullException.ThrowIfNull(block);
        var a11y = block.A11y;
        if (a11y?.Label is null && NeedsName(block) && Name(block) is { } name)
            a11y = (a11y ?? new BlockA11y()) with { Label = name };
        if (block.Type == "image" && a11y?.Label is null && a11y?.Decorative is null)
            a11y = (a11y ?? new BlockA11y()) with { Decorative = true };
        return ViewAnnotations.CopyFrom(
            block with
            {
                A11y = a11y,
                Children = block.Children is null ? null : [.. block.Children.Select(Apply)],
                Item = block.Item is null ? null : Apply(block.Item),
            },
            block);
    }

    /// <summary>Actionable, or an icon alone (an <c>icon</c>, or a button with an icon and no label).</summary>
    public static bool NeedsName(Block block)
    {
        ArgumentNullException.ThrowIfNull(block);
        return block.Action is not null
            || block.Type == "icon"
            || (block.Props?.ContainsKey("icon") == true && block.Props?.ContainsKey("label") != true);
    }

    private static string? Name(Block block) =>
        NameProps.Select(p => block.Props?.GetValueOrDefault(p)?.AsString()).FirstOrDefault(n => !string.IsNullOrWhiteSpace(n));
}
