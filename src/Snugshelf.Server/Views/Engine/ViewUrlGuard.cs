using Snugshelf.Addons.Abstractions.Views;

namespace Snugshelf.Server.Views.Engine;

/// <summary>
/// The runtime guard on a resolved document (VIEWS.md 4.4, 5): every <c>source.url</c>, <c>source.next</c>,
/// <c>call</c> (toggles included) and <c>submit</c> must name an operation of the running host with that method, and a
/// literal URL must start with <c>/api/v1/</c> and match the operation's path. A section with a wrong source is removed;
/// a wrong action is removed, and a button left without an action with it. Every removal is logged as an error: it is a
/// builder bug, never a client problem.
/// </summary>
public sealed partial class ViewUrlGuard(ApiOperationIndex operations, ILogger<ViewUrlGuard> logger)
{
    public ViewDocument Apply(ViewDocument document)
    {
        ArgumentNullException.ThrowIfNull(document);
        var sections = document.Sections.Select(s => Section(document.Route, s)).OfType<ViewSection>().ToList();
        return document with { Sections = sections, Toolbar = Blocks(document.Route, document.Toolbar) };
    }

    public ViewSection? Section(string route, ViewSection section)
    {
        ArgumentNullException.ThrowIfNull(section);
        if (section.Data?.Source is { } source
            && (!operations.Matches(source.Operation, "GET", source.Url)
                || (source.Next is { } next && !operations.Matches(source.Operation, "GET", next))))
        {
            LogRemoved(logger, route, section.Id, source.Operation, "GET", source.Url);
            return null;
        }

        if (Block(route, section.Block) is not { } block)
            return null;
        var empty = section.Empty is null ? null : Block(route, section.Empty);
        return section with { Block = block, Empty = empty };
    }

    private IReadOnlyList<Block> Blocks(string route, IReadOnlyList<Block> blocks) =>
        [.. blocks.Select(b => Block(route, b)).OfType<Block>()];

    private Block? Block(string route, Block block)
    {
        var action = block.Action;
        if (action is not null && !Valid(route, action))
        {
            if (block.Type == "button")
                return null;
            action = null;
        }

        return block with
        {
            Action = action,
            Children = block.Children is null ? null : Blocks(route, block.Children),
            Item = block.Item is null ? null : Block(route, block.Item),
        };
    }

    private bool Valid(string route, ViewAction action) =>
        action switch
        {
            CallAction call => Check(route, call.Operation, call.Method, call.Url),
            SubmitAction submit => Check(route, submit.Operation, submit.Method, submit.Url),
            ToggleAction toggle => Check(route, toggle.On.Operation, toggle.On.Method, toggle.On.Url)
                && Check(route, toggle.Off.Operation, toggle.Off.Method, toggle.Off.Url),
            _ => true,
        };

    /// <summary>A bound URL (item templates) cannot be matched before the client fills it, so only operation and method count.</summary>
    private bool Check(string route, string operation, string method, PropValue url)
    {
        var literal = url.AsString();
        if (operations.Matches(operation, method, literal))
            return true;
        LogRemoved(logger, route, "action", operation, method, literal ?? "(bound)");
        return false;
    }

    [LoggerMessage(Level = LogLevel.Error, Message = "View {Route}: removed {Node}, {Operation} {Method} {Url} is no operation of this server")]
    private static partial void LogRemoved(ILogger logger, string route, string node, string operation, string method, string url);
}
