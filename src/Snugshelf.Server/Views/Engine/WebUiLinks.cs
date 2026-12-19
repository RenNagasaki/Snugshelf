using Snugshelf.Addons.Abstractions.Views;

namespace Snugshelf.Server.Views.Engine;

/// <summary>
/// Makes the hand-off targets of a resolved document absolute (D163): a <c>handoff</c> action or block whose URL is a
/// WebUI path (anything not starting with <c>http</c>, from <c>RequiresBrowser</c> or a WebUI <c>WebUrl</c>) gets the
/// WebUI origin in front, built like the device-code verification URL: scheme and <c>Host</c> of the request, then
/// <c>Http:BaseUrl</c> (a proxy may strip the prefix), else the request's path base.
/// </summary>
public static class WebUiLinks
{
    /// <summary>The WebUI origin with path base and no trailing slash, for example <c>https://media.example.org/snugshelf</c>.</summary>
    public static string Origin(HttpRequest request, string? baseUrl)
    {
        ArgumentNullException.ThrowIfNull(request);
        var basePath = string.IsNullOrEmpty(baseUrl) ? request.PathBase.ToUriComponent() : baseUrl;
        return request.Scheme + "://" + request.Host.ToUriComponent() + basePath.TrimEnd('/');
    }

    public static ViewDocument Apply(ViewDocument document, string origin)
    {
        ArgumentNullException.ThrowIfNull(document);
        return document with { Sections = [.. document.Sections.Select(s => Apply(s, origin))], Toolbar = Blocks(document.Toolbar, origin) };
    }

    public static ViewSection Apply(ViewSection section, string origin)
    {
        ArgumentNullException.ThrowIfNull(section);
        ArgumentNullException.ThrowIfNull(origin);
        return section with { Block = Block(section.Block, origin), Empty = section.Empty is null ? null : Block(section.Empty, origin) };
    }

    /// <summary><paramref name="url"/> unchanged when it starts with <c>http</c>, else the origin plus the path (one slash between).</summary>
    public static string Absolute(string url, string origin)
    {
        ArgumentNullException.ThrowIfNull(url);
        if (url.StartsWith("http", StringComparison.OrdinalIgnoreCase))
            return url;
        return origin + (url.StartsWith('/') ? url : "/" + url);
    }

    private static IReadOnlyList<Block> Blocks(IReadOnlyList<Block> blocks, string origin) => [.. blocks.Select(b => Block(b, origin))];

    private static Block Block(Block block, string origin)
    {
        var props = block.Props;
        if (block.Type == "handoff" && props?.GetValueOrDefault("url")?.AsString() is { } url)
            props = props.With("url", Absolute(url, origin));
        return block with
        {
            Props = props,
            Action = block.Action is HandoffAction { Url: var target } handoff && target.AsString() is { } literal
                ? handoff with { Url = Absolute(literal, origin) }
                : block.Action,
            Children = block.Children is null ? null : Blocks(block.Children, origin),
            Item = block.Item is null ? null : Block(block.Item, origin),
        };
    }
}
