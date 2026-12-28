using Snugshelf.Addons.Abstractions.Http;
using Snugshelf.Addons.Abstractions.Views;

namespace Snugshelf.Addons.Abstractions.ViewContributions;

/// <summary>Links of addon views to web pages (contract 1.8.0, host service).</summary>
public interface IViewLinks
{
    /// <summary>
    /// The absolute URL of the WebUI page <paramref name="path"/> (for example <c>/account</c>) as the client of the current
    /// request reaches it, for an <see cref="OpenUrlAction"/>. Outside a request there is no origin and the path comes
    /// back as it is.
    /// </summary>
    /// <exception cref="ArgumentException"><paramref name="path"/> breaks the rule of <see cref="AddonServerPath"/>.</exception>
    string GetWebUiUrl(string path);

    /// <summary>
    /// Marks <paramref name="action"/> with the web page a client without that engine opens instead: the action then
    /// becomes a <see cref="HandoffAction"/> to it. <paramref name="url"/> is an absolute <c>https</c> URL or, inside an item
    /// template, a binding to one; a binding outside a template gives no hand-off.
    /// An action of the engine <c>trailer-embed</c> still goes on a client without a web engine.
    /// <para>Use the returned action. The mark belongs to that object: a copy (<c>with</c>) has none.</para>
    /// </summary>
    /// <exception cref="ArgumentException"><paramref name="url"/> is a literal other than an absolute <c>https</c> URL.</exception>
    EngineAction WithWebPage(EngineAction action, PropValue url);
}
