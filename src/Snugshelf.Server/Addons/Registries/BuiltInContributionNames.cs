using Snugshelf.Addons.Abstractions.LibraryTypes;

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
/// The live built-in names the loader checks addon contributions against (work package scope 2): read from every
/// registered <see cref="IBuiltInLibraryTypes"/> and <see cref="IBuiltInViewKeys"/> when the loader asks.
/// </summary>
public sealed class BuiltInContributionNames(IEnumerable<IBuiltInLibraryTypes> libraryTypes, IEnumerable<IBuiltInViewKeys> viewKeys)
{
    /// <summary>Every built-in library type with its kinds, in registration order.</summary>
    public IReadOnlyList<(string Name, IReadOnlyList<KindDescriptor> Kinds)> LibraryTypes =>
        [.. libraryTypes.SelectMany(s => s.LibraryTypes).Select(t => (t.Name, (IReadOnlyList<KindDescriptor>)[.. t.Kinds]))];

    public IReadOnlyList<string> RoutePatterns => [.. viewKeys.SelectMany(s => s.RoutePatterns)];

    public IReadOnlySet<string> NavigationKeys => viewKeys.SelectMany(s => s.NavigationKeys).ToHashSet(StringComparer.Ordinal);

    public IReadOnlySet<string> SettingsTabKeys => viewKeys.SelectMany(s => s.SettingsTabKeys).ToHashSet(StringComparer.Ordinal);
}
