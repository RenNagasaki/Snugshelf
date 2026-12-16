using Snugshelf.Addons.Abstractions.Views;

namespace Snugshelf.Server.Views.Resolution;

/// <summary>
/// One block type the server renders (VIEWS.md 6.6): its versions, the props that take a binding, whether it only
/// holds other blocks, and for a semantic block the builder of its fallback tree.
/// </summary>
/// <param name="Type">Block type.</param>
/// <param name="Versions">Every version the server renders, ascending.</param>
/// <param name="Bindable">Props that may carry a binding; a binding on any other prop is removed.</param>
/// <param name="Container">The block draws nothing but its children or item template, so it is dropped once they are all removed.</param>
/// <param name="FallbackType">The type <see cref="Fallback"/> produces at its root; <c>null</c> for a primitive.</param>
/// <param name="Fallback">Builds the replacement for a client without the block; <c>null</c> for a primitive.</param>
public sealed record BlockDefinition(
    string Type,
    IReadOnlyList<int> Versions,
    IReadOnlySet<string> Bindable,
    bool Container,
    string? FallbackType,
    Func<Block, Block>? Fallback)
{
    public bool IsPrimitive => Fallback is null;
}

/// <summary>The block types the server renders, keyed by type.</summary>
public sealed class BlockCatalogue
{
    private readonly Dictionary<string, BlockDefinition> definitions;

    public BlockCatalogue(IEnumerable<BlockDefinition> definitions)
    {
        ArgumentNullException.ThrowIfNull(definitions);
        this.definitions = definitions.ToDictionary(d => d.Type, StringComparer.Ordinal);
    }

    public IEnumerable<BlockDefinition> Definitions => definitions.Values;

    public BlockDefinition? Find(string type) => definitions.GetValueOrDefault(type);

    /// <summary>A copy in which <paramref name="type"/> renders <paramref name="versions"/>.</summary>
    internal BlockCatalogue WithVersions(string type, IReadOnlyList<int> versions) =>
        new(definitions.Values.Select(d => d.Type == type ? d with { Versions = [.. versions.Order()] } : d));
}
