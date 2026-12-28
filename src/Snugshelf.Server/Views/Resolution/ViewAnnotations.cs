using System.Runtime.CompilerServices;
using Snugshelf.Addons.Abstractions.Views;

namespace Snugshelf.Server.Views.Resolution;

/// <summary>
/// Server-internal marks on one node of a view document. They live outside the serialized types and never reach a
/// client; the resolver reads them (VIEWS.md 6.4).
/// </summary>
public sealed record ViewAnnotation
{
    /// <summary>
    /// The web page of an <c>engine</c> target (YouTube video, trailer): a missing engine becomes a <c>handoff</c> to it. A
    /// literal URL, or inside an item template a binding to the entry's URL (<c>view.webUrl</c>, VIEWS.md 4.3).
    /// </summary>
    public PropValue? WebUrl { get; init; }

    /// <summary>
    /// The web page an addon set on its own <c>engine</c> action (<c>IViewLinks.WithWebPage</c>, contract 1.8.0), used like
    /// <see cref="WebUrl"/>. No host mark: it stays when the dispatch strips those from addon content.
    /// </summary>
    public PropValue? AddonWebPage { get; init; }

    /// <summary>The web page of an engine action, whoever set it.</summary>
    public PropValue? WebPage => WebUrl ?? AddonWebPage;

    /// <summary>The WebUI page that runs a browser-only flow; without a web engine the node becomes a <c>handoff</c> to it.</summary>
    public string? RequiresBrowser { get; init; }

    /// <summary>Sent only to an admin in a client with the admin capability.</summary>
    public bool AdminOnly { get; init; }

    /// <summary>Never sent under store policy <c>apple</c>.</summary>
    public bool StoreHidden { get; init; }

    /// <summary>
    /// The addon whose contribution built this section or toolbar block (D168 (5)): its URLs may name that addon's named
    /// endpoints besides host operations (<c>ViewUrlGuard</c>); host content has none.
    /// </summary>
    public string? AddonOwner { get; init; }

    /// <summary>
    /// A section the host built for an item page (contract 1.7.0): it stays host content when an addon returns it, so
    /// <see cref="AddonOwner"/> is never set on it.
    /// </summary>
    public bool HostBuilt { get; init; }
}

/// <summary>
/// Attaches <see cref="ViewAnnotation"/>s to a <see cref="Block"/>, <see cref="ViewSection"/> or <see cref="ViewAction"/>
/// by reference. A copy made with <c>with</c> does not carry them; the resolver copies them onto every node it rebuilds.
/// </summary>
public static class ViewAnnotations
{
    private static readonly ConditionalWeakTable<object, ViewAnnotation> Table = new();

    public static T WebUrl<T>(this T node, string url)
        where T : class =>
        Set(node, a => a with { WebUrl = NonEmpty(url, nameof(url)) });

    /// <summary>A web page bound to the entry of an item template; outside a template the resolver drops the hand-off.</summary>
    public static T WebUrl<T>(this T node, Binding url)
        where T : class
    {
        ArgumentNullException.ThrowIfNull(url);
        return Set(node, a => a with { WebUrl = url });
    }

    /// <summary>The web page an addon set on <paramref name="action"/>: a literal <c>https</c> URL or a binding.</summary>
    public static T AddonWebPage<T>(this T action, PropValue url)
        where T : ViewAction
    {
        ArgumentNullException.ThrowIfNull(url);
        return Set(action, a => a with { AddonWebPage = url });
    }

    public static T RequiresBrowser<T>(this T node, string webUiPath)
        where T : class =>
        Set(node, a => a with { RequiresBrowser = NonEmpty(webUiPath, nameof(webUiPath)) });

    public static T AdminOnly<T>(this T node)
        where T : class =>
        Set(node, a => a with { AdminOnly = true });

    public static T StoreHidden<T>(this T node)
        where T : class =>
        Set(node, a => a with { StoreHidden = true });

    public static ViewSection HostBuilt(this ViewSection section) => Set(section, a => a with { HostBuilt = true });

    public static T OwnedBy<T>(this T node, string addonId)
        where T : class =>
        Set(node, a => a with { AddonOwner = NonEmpty(addonId, nameof(addonId)) });

    /// <summary>The marks of <paramref name="node"/>, or <c>null</c> when it has none.</summary>
    public static ViewAnnotation? Of(object? node) =>
        node is not null && Table.TryGetValue(node, out var annotation) ? annotation : null;

    /// <summary>Gives <paramref name="target"/> the marks of <paramref name="source"/>; returns <paramref name="target"/>.</summary>
    internal static T CopyFrom<T>(T target, object source)
        where T : class
    {
        if (!ReferenceEquals(target, source) && Table.TryGetValue(source, out var annotation))
            Table.AddOrUpdate(target, annotation);
        return target;
    }

    /// <summary>
    /// <paramref name="block"/> without a host mark on it or below: only a block taken from a host-built section has one.
    /// The marked nodes are copied, because the section they come from may be in the same document. The web page an addon
    /// set on an action stays.
    /// </summary>
    internal static Block WithoutHostMarks(Block block)
    {
        ArgumentNullException.ThrowIfNull(block);
        var action = block.Action is null ? null : WithoutHostMarks(block.Action);
        IReadOnlyList<Block>? children = block.Children is null ? null : [.. block.Children.Select(WithoutHostMarks)];
        if (children is not null && children.SequenceEqual(block.Children!, ReferenceEqualityComparer.Instance))
            children = block.Children;
        var item = block.Item is null ? null : WithoutHostMarks(block.Item);
        return HasHostMark(block) || !ReferenceEquals(action, block.Action) || !ReferenceEquals(children, block.Children) || !ReferenceEquals(item, block.Item)
            ? block with { Action = action, Children = children, Item = item }
            : block;
    }

    private static ViewAction WithoutHostMarks(ViewAction action)
    {
        if (action is ToggleAction toggle && (HasHostMark(toggle.On) || HasHostMark(toggle.Off)))
            return KeepAddonWebPage(toggle with { On = KeepAddonWebPage(toggle.On with { }, toggle.On), Off = KeepAddonWebPage(toggle.Off with { }, toggle.Off) }, toggle);
        return HasHostMark(action) ? KeepAddonWebPage(action with { }, action) : action;
    }

    private static T KeepAddonWebPage<T>(T copy, T source)
        where T : ViewAction =>
        Of(source)?.AddonWebPage is { } page ? copy.AddonWebPage(page) : copy;

    private static bool HasHostMark(object node) =>
        Of(node) is { } marks && marks with { AddonOwner = null, AddonWebPage = null } != new ViewAnnotation();

    private static T Set<T>(T node, Func<ViewAnnotation, ViewAnnotation> change)
        where T : class
    {
        ArgumentNullException.ThrowIfNull(node);
        if (node is not (Block or ViewSection or ViewAction))
            throw new ArgumentException($"Only blocks, sections and actions carry view annotations, not {node.GetType().Name}.", nameof(node));
        Table.AddOrUpdate(node, change(Of(node) ?? new ViewAnnotation()));
        return node;
    }

    private static string NonEmpty(string value, string name)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(value, name);
        return value;
    }
}
