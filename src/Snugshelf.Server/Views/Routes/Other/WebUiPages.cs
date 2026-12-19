using Snugshelf.Addons.Abstractions.Views;
using Snugshelf.Server.Configuration;
using Snugshelf.Server.Views.Engine;
using Snugshelf.Server.Views.Resolution;

namespace Snugshelf.Server.Views.Routes.Other;

/// <summary>
/// Links to WebUI pages that run a flow a described view cannot (Plex sign-in, a key shown once, the full license
/// text). An <c>openUrl</c> needs an absolute URL, so the page path is joined to the request origin like
/// <see cref="WebUiLinks.Origin"/>; outside a request it stays a path. The node is marked
/// <see cref="ViewAnnotations.RequiresBrowser{T}"/>, so a client without a web engine gets a <c>handoff</c> instead.
/// </summary>
public sealed class WebUiPages(IHttpContextAccessor accessor, SettingsLoadResult settings)
{
    public const string Account = "/account";
    public const string Devices = "/devices";
    public const string PlexSelfImport = "/account/plex";
    public const string YouTubeAccount = "/account/youtube";
    public const string About = "/about";

    public string Url(string path)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        return accessor.HttpContext?.Request is { } request
            ? WebUiLinks.Absolute(path, WebUiLinks.Origin(request, settings.Settings?.Http.BaseUrl))
            : path;
    }

    /// <summary>A button that opens the WebUI page <paramref name="path"/> (a hand-off without a web engine).</summary>
    public Block Button(string label, string path, string? style = null) =>
        Engine.Blocks.ViewBlocks.Button(label, new OpenUrlAction { Url = Url(path) }, style: style).RequiresBrowser(path);
}
