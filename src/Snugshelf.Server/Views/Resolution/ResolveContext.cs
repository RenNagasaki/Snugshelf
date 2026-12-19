using Snugshelf.Server.Views.Catalogue;

namespace Snugshelf.Server.Views.Resolution;

/// <summary>
/// Everything the resolver and the model enrichment decide by (VIEWS.md 6.4): the client catalogue of the request,
/// its hash, whether the signed-in user is an admin, and the request language.
/// </summary>
public sealed record ResolveContext(ClientCatalogueDocument Catalogue, string CatalogueHash, bool UserIsAdmin, string Language)
{
    public bool HasBlock(string type, int version) => Catalogue.HasBlock(type, version);

    /// <summary>Whether the client reported <paramref name="type"/> in <paramref name="version"/> with every feature named.</summary>
    public bool HasEngine(string type, int version, IEnumerable<string> features) =>
        Catalogue.Engines.Any(e => string.Equals(e.Type, type, StringComparison.Ordinal) && e.V == version
            && features.All(f => e.Features.Contains(f, StringComparer.Ordinal)));

    public bool HasIcon(string name) => Catalogue.Icons.Contains(name, StringComparer.Ordinal);

    /// <summary>Admin content only for an admin in a client that reports the admin capability (VIEWS.md 1 principle 4).</summary>
    public bool AdminCapable => Catalogue.Capabilities.Admin && UserIsAdmin;

    public bool WebEngine => Catalogue.Capabilities.WebEngine;

    /// <summary><c>null</c> or <see cref="ClientCatalogueValues.StorePolicyApple"/>.</summary>
    public string? StorePolicy => Catalogue.Capabilities.StorePolicy;

    public bool IsApple => string.Equals(StorePolicy, ClientCatalogueValues.StorePolicyApple, StringComparison.Ordinal);
}
