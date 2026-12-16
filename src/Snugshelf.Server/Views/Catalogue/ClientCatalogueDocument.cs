namespace Snugshelf.Server.Views.Catalogue;

/// <summary>
/// A normalized client catalogue (VIEWS.md 6.1, 6.2): what a client can draw and run. Every list is sorted and free of
/// duplicates (<see cref="ClientCatalogueNormalizer"/>); this is the stored form and the one views resolve against.
/// </summary>
public sealed record ClientCatalogueDocument(
    ClientCatalogueClient Client,
    IReadOnlyList<int> Formats,
    IReadOnlyList<ClientCatalogueBlock> Blocks,
    IReadOnlyList<ClientCatalogueEngine> Engines,
    IReadOnlyList<string> Icons,
    ClientCatalogueCapabilities Capabilities)
{
    /// <summary>Whether the client reported <paramref name="type"/> in version <paramref name="version"/>.</summary>
    public bool HasBlock(string type, int version) =>
        Blocks.Any(b => string.Equals(b.Type, type, StringComparison.Ordinal) && b.V.Contains(version));
}

/// <param name="Name">Client name, for example <c>snugshelf-apple</c>.</param>
/// <param name="Version">Client version, compared with <c>minClientVersion</c>.</param>
/// <param name="Platform">One of <see cref="ClientCatalogueValues.Platforms"/>.</param>
public sealed record ClientCatalogueClient(string Name, string Version, string Platform);

/// <param name="Type">Block type, for example <c>hubRow</c>.</param>
/// <param name="V">Every version of the block the client can draw, ascending.</param>
public sealed record ClientCatalogueBlock(string Type, IReadOnlyList<int> V);

/// <param name="Type">Engine type, for example <c>video-player</c>.</param>
/// <param name="V">Engine version.</param>
/// <param name="Features">Engine features, for example <c>libass</c>, sorted.</param>
public sealed record ClientCatalogueEngine(string Type, int V, IReadOnlyList<string> Features);

/// <param name="Input">Any of <see cref="ClientCatalogueValues.Inputs"/>, sorted.</param>
/// <param name="WebEngine">The client can show web content (tvOS: false).</param>
/// <param name="Admin">The client has admin views.</param>
/// <param name="StorePolicy"><c>null</c> or <see cref="ClientCatalogueValues.StorePolicyApple"/>.</param>
/// <param name="Languages">Languages of the client's native engines; never the request language (VIEWS.md 9.1).</param>
public sealed record ClientCatalogueCapabilities(
    IReadOnlyList<string> Input,
    bool WebEngine,
    bool Admin,
    string? StorePolicy,
    IReadOnlyList<string> Languages);

/// <summary>
/// Body of <c>registerCatalogue</c> as a client sends it (VIEWS.md 6.1). <c>engines</c>, <c>icons</c>, engine
/// <c>features</c> and <c>languages</c> may be left out (empty); <c>webEngine</c> and <c>admin</c> default to false,
/// <c>storePolicy</c> to null.
/// </summary>
/// <param name="Client">Client name, version and platform.</param>
/// <param name="Formats">View format majors the client can read (VIEWS.md 7.1).</param>
/// <param name="Blocks">Every block the client can draw with every version of it; at most 500 entries.</param>
/// <param name="Capabilities">Facts about the client that change presentation, never rights.</param>
/// <param name="Engines">Native engines with one version and its features each; at most 50 entries.</param>
/// <param name="Icons">Symbol names the client can draw (VIEWS.md 6.5).</param>
public sealed record ClientCatalogueRequest(
    ClientCatalogueRequestClient Client,
    IReadOnlyList<int> Formats,
    IReadOnlyList<ClientCatalogueRequestBlock> Blocks,
    ClientCatalogueRequestCapabilities Capabilities,
    IReadOnlyList<ClientCatalogueRequestEngine>? Engines = null,
    IReadOnlyList<string>? Icons = null);

/// <param name="Name">Client name, at most 100 characters.</param>
/// <param name="Version">Client version, at most 100 characters.</param>
/// <param name="Platform"><c>ios</c>, <c>ipados</c>, <c>macos</c>, <c>tvos</c>, <c>android</c>, <c>androidtv</c> or <c>web</c>.</param>
public sealed record ClientCatalogueRequestClient(string Name, string Version, string Platform);

/// <param name="Type">Block type.</param>
/// <param name="V">Every version of the block the client can draw, at least one.</param>
public sealed record ClientCatalogueRequestBlock(string Type, IReadOnlyList<int> V);

/// <param name="Type">Engine type.</param>
/// <param name="V">Engine version.</param>
/// <param name="Features">Engine features.</param>
public sealed record ClientCatalogueRequestEngine(string Type, int V, IReadOnlyList<string>? Features = null);

/// <param name="Input">Any of <c>focus</c>, <c>touch</c>, <c>pointer</c>.</param>
/// <param name="WebEngine">The client can show web content.</param>
/// <param name="Admin">The client has admin views.</param>
/// <param name="StorePolicy"><c>null</c> or <c>apple</c>.</param>
/// <param name="Languages">Languages of the client's native engines.</param>
public sealed record ClientCatalogueRequestCapabilities(
    IReadOnlyList<string> Input,
    bool WebEngine = false,
    bool Admin = false,
    string? StorePolicy = null,
    IReadOnlyList<string>? Languages = null);

/// <summary>The closed value sets of a catalogue (VIEWS.md 6.1).</summary>
public static class ClientCatalogueValues
{
    public static readonly IReadOnlyList<string> Platforms = ["ios", "ipados", "macos", "tvos", "android", "androidtv", "web"];

    public static readonly IReadOnlyList<string> Inputs = ["focus", "touch", "pointer"];

    public const string StorePolicyApple = "apple";
}

/// <summary>Answer of <c>registerCatalogue</c>.</summary>
/// <param name="Hash">Lowercase hex SHA-256 of the normalized catalogue; the client sends it as <c>Snugshelf-Catalogue</c>.</param>
public sealed record ClientCatalogueRegistered(string Hash);
