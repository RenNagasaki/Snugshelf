using Snugshelf.Addons.Abstractions.Http;
using Snugshelf.Addons.Abstractions.ViewContributions;
using Snugshelf.Addons.Abstractions.Views;
using Snugshelf.Server.Views.Resolution;
using Snugshelf.Server.Views.Routes.Other;

namespace Snugshelf.Server.Addons.Hosting;

/// <summary><see cref="IViewLinks"/> (contract 1.8.0), the same for every addon.</summary>
public sealed class AddonViewLinks(WebUiPages pages) : IViewLinks
{
    public string GetWebUiUrl(string path)
    {
        ArgumentNullException.ThrowIfNull(path);
        if (!AddonServerPath.IsValid(path))
            throw new ArgumentException("A WebUI path starts with one '/' and has no '//', backslash or control character.", nameof(path));
        return pages.Url(path);
    }

    public EngineAction WithWebPage(EngineAction action, PropValue url)
    {
        ArgumentNullException.ThrowIfNull(action);
        ArgumentNullException.ThrowIfNull(url);
        if (url is not Binding && !IsHttps(url.AsString()))
            throw new ArgumentException("The web page of an engine action is an absolute https URL or a binding.", nameof(url));
        // A copy: the action may be shared with a host-built section, which keeps its own marks.
        return (action with { }).AddonWebPage(url);
    }

    // Uri trims surrounding spaces and accepts "https:host", but the client gets the text as it is.
    private static bool IsHttps(string? url) =>
        url is not null
        && url.StartsWith("https://", StringComparison.OrdinalIgnoreCase)
        && !url.Any(c => char.IsWhiteSpace(c) || char.IsControl(c))
        && Uri.TryCreate(url, UriKind.Absolute, out _);
}
