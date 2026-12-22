using Snugshelf.Addons.Abstractions.LibraryTypes;
using Snugshelf.Metadata.Discover;
using Snugshelf.Metadata.Providers;

namespace Snugshelf.Server.Addons.Registries;

/// <summary>
/// The built-in library types an addon may not take a name or a kind (with a different descriptor) from. Register one
/// singleton per source; without any there are none.
/// </summary>
public interface IBuiltInLibraryTypes
{
    IReadOnlyList<ILibraryType> LibraryTypes { get; }
}

/// <summary>
/// The built-in view keys an addon contribution may not take: route patterns (as the view route table holds them),
/// root navigation keys and settings tab keys. Register one singleton per source; without any there are none.
/// </summary>
public interface IBuiltInViewKeys
{
    IReadOnlyList<string> RoutePatterns { get; }

    IReadOnlyList<string> NavigationKeys { get; }

    IReadOnlyList<string> SettingsTabKeys { get; }
}

/// <summary>
/// The built-in provider names an addon provider may not take (contract 1.4.0): metadata provider ids, catalogue
/// provider ids and the identity keys of the built-in metadata providers. Register one singleton per source.
/// </summary>
public interface IBuiltInProviderIds
{
    IReadOnlyList<string> MetadataProviderIds { get; }

    IReadOnlyList<string> CatalogueProviderIds { get; }

    IReadOnlyList<string> IdentityKeys { get; }
}

/// <summary>The built-in providers of <c>Snugshelf.Metadata</c>, read from their registrations when asked.</summary>
public sealed class MetadataBuiltInProviderIds(IEnumerable<IBuiltInMetadataProvider> metadata, IEnumerable<IBuiltInCatalogueProvider> catalogue)
    : IBuiltInProviderIds
{
    public IReadOnlyList<string> MetadataProviderIds => [.. metadata.Select(p => p.Id)];

    public IReadOnlyList<string> CatalogueProviderIds => [.. catalogue.Select(p => p.Id)];

    public IReadOnlyList<string> IdentityKeys => [.. metadata.SelectMany(p => p.IdentityKeys).Distinct(StringComparer.Ordinal)];
}

/// <summary>A built-in library type's shape for the feed source check (contract 1.6.0): items, and an own built-in library view.</summary>
public sealed record BuiltInLibraryTypeShape(string Name, bool HasItems, bool HasOwnLibraryView);

/// <summary>
/// The live built-in names the loader checks addon contributions against (work package scope 2): read from every
/// registered <see cref="IBuiltInLibraryTypes"/>, <see cref="IBuiltInViewKeys"/>, <see cref="IBuiltInProviderIds"/> and
/// <see cref="BuiltInLibraryView"/> when the loader asks.
/// </summary>
public sealed class BuiltInContributionNames(
    IEnumerable<IBuiltInLibraryTypes> libraryTypes,
    IEnumerable<IBuiltInViewKeys> viewKeys,
    IEnumerable<IBuiltInProviderIds> providerIds,
    IEnumerable<BuiltInLibraryView> libraryViews)
{
    /// <summary>Every built-in library type with its kinds, in registration order.</summary>
    public IReadOnlyList<(string Name, IReadOnlyList<KindDescriptor> Kinds)> LibraryTypes =>
        [.. libraryTypes.SelectMany(s => s.LibraryTypes).Select(t => (t.Name, (IReadOnlyList<KindDescriptor>)[.. t.Kinds]))];

    /// <summary>Every built-in library type with whether it holds items and whether a built-in library view covers it.</summary>
    public IReadOnlyList<BuiltInLibraryTypeShape> LibraryTypeShapes =>
        [.. libraryTypes.SelectMany(s => s.LibraryTypes).Select(t => new BuiltInLibraryTypeShape(t.Name, t.HasItems,
            libraryViews.Any(v => v.Covers(ContractLibraryTypes.BuiltIn(t)))))];

    public IReadOnlyList<string> RoutePatterns => [.. viewKeys.SelectMany(s => s.RoutePatterns)];

    public IReadOnlySet<string> NavigationKeys => viewKeys.SelectMany(s => s.NavigationKeys).ToHashSet(StringComparer.Ordinal);

    public IReadOnlySet<string> SettingsTabKeys => viewKeys.SelectMany(s => s.SettingsTabKeys).ToHashSet(StringComparer.Ordinal);

    public IReadOnlySet<string> MetadataProviderIds => providerIds.SelectMany(s => s.MetadataProviderIds).ToHashSet(StringComparer.Ordinal);

    public IReadOnlySet<string> CatalogueProviderIds => providerIds.SelectMany(s => s.CatalogueProviderIds).ToHashSet(StringComparer.Ordinal);

    public IReadOnlySet<string> IdentityKeys => providerIds.SelectMany(s => s.IdentityKeys).ToHashSet(StringComparer.Ordinal);
}
