using Snugshelf.Addons.Abstractions.Views;
using Snugshelf.Server.Views.Resolution;

namespace Snugshelf.Server.Views.Engine;

/// <summary>
/// The runtime guard on a resolved document (VIEWS.md 4.4, 5): every <c>source.url</c>, <c>source.next</c>,
/// <c>call</c> (toggles included) and <c>submit</c> must name an operation of the running host with that method, and a
/// literal URL must start with <c>/api/v1/</c> and match the operation's path. A named addon endpoint
/// (<c>&lt;addonId&gt;:&lt;name&gt;</c>) counts only inside content of that addon (the section's or toolbar block's
/// <see cref="ViewAnnotation.AddonOwner"/>, set by the dispatch for addons available to the request, D168 (5)); host
/// content never names one. A section with a wrong source is removed; a wrong action is removed, and a button left
/// without an action with it. Every removal is logged as an error: it is a builder bug, never a client problem.
/// </summary>
public sealed partial class ViewUrlGuard(ApiOperationIndex operations, ILogger<ViewUrlGuard> logger)
{
    public ViewDocument Apply(ViewDocument document)
    {
        ArgumentNullException.ThrowIfNull(document);
        var sections = document.Sections.Select(s => Section(document.Route, s)).OfType<ViewSection>().ToList();
        var toolbar = document.Toolbar.Select(b => Block(document.Route, ViewAnnotations.Of(b)?.AddonOwner, b)).OfType<Block>().ToList();
        return document with { Sections = sections, Toolbar = toolbar };
    }

    public ViewSection? Section(string route, ViewSection section)
    {
        ArgumentNullException.ThrowIfNull(section);
        var owner = ViewAnnotations.Of(section)?.AddonOwner;
        if (section.Data?.Source is { } source
            && (!Allowed(owner, source.Operation, "GET", source.Url)
                || (source.Next is { } next && !Allowed(owner, source.Operation, "GET", next))))
        {
            LogRemoved(logger, route, section.Id, source.Operation, "GET", source.Url);
            return null;
        }

        if (Block(route, owner, section.Block) is not { } block)
            return null;
        var empty = section.Empty is null ? null : Block(route, owner, section.Empty);
        return ViewAnnotations.CopyFrom(section with { Block = block, Empty = empty }, section);
    }

    private IReadOnlyList<Block> Blocks(string route, string? owner, IReadOnlyList<Block> blocks) =>
        [.. blocks.Select(b => Block(route, owner, b)).OfType<Block>()];

    private Block? Block(string route, string? owner, Block block)
    {
        var action = block.Action;
        if (action is not null && !Valid(route, owner, action))
        {
            if (block.Type == "button")
                return null;
            action = null;
        }

        return ViewAnnotations.CopyFrom(block with
        {
            Action = action,
            Children = block.Children is null ? null : Blocks(route, owner, block.Children),
            Item = block.Item is null ? null : Block(route, owner, block.Item),
        }, block);
    }

    private bool Valid(string route, string? owner, ViewAction action) =>
        action switch
        {
            CallAction call => Check(route, owner, call.Operation, call.Method, call.Url),
            SubmitAction submit => Check(route, owner, submit.Operation, submit.Method, submit.Url),
            ToggleAction toggle => Check(route, owner, toggle.On.Operation, toggle.On.Method, toggle.On.Url)
                && Check(route, owner, toggle.Off.Operation, toggle.Off.Method, toggle.Off.Url),
            _ => true,
        };

    /// <summary>A bound URL (item templates) cannot be matched before the client fills it, so only operation and method count.</summary>
    private bool Check(string route, string? owner, string operation, string method, PropValue url)
    {
        var literal = url.AsString();
        if (Allowed(owner, operation, method, literal))
            return true;
        LogRemoved(logger, route, "action", operation, method, literal ?? "(bound)");
        return false;
    }

    private bool Allowed(string? owner, string operation, string method, string? url) =>
        (ApiOperationIndex.AddonOf(operation) is not { } addonId || string.Equals(addonId, owner, StringComparison.Ordinal))
        && operations.Matches(operation, method, url);

    [LoggerMessage(Level = LogLevel.Error, Message = "View {Route}: removed {Node}, {Operation} {Method} {Url} is no operation of this server")]
    private static partial void LogRemoved(ILogger logger, string route, string node, string operation, string method, string url);
}
