using Snugshelf.Core.Entities;

namespace Snugshelf.Core.Items.Kinds;

/// <summary>
/// The registered item kinds (D165), built from every <see cref="Libraries.ILibraryTypeHandler.Kinds"/>. A kind no
/// handler registers has no descriptor and no role: it is inert. The kind lists are arrays at runtime, so EF translates
/// <c>Contains</c> over them on both providers (spike of 2026-12-17).
/// </summary>
public interface IItemKinds
{
    /// <summary>
    /// Every registered kind: those with <see cref="ItemKindFlags.Listed"/> first, then the rest; within each by role
    /// (<see cref="ItemKindRole"/> order), then by ordinal name. This is the order of the OpenAPI enum <c>ItemKind</c>.
    /// </summary>
    IReadOnlyList<ItemKind> All { get; }

    /// <summary>Kinds with a playable role, in <see cref="All"/> order.</summary>
    IReadOnlyList<ItemKind> Playable { get; }

    /// <summary>Kinds with a container role, in <see cref="All"/> order.</summary>
    IReadOnlyList<ItemKind> Containers { get; }

    /// <summary>Kinds with a top-level role, in <see cref="All"/> order.</summary>
    IReadOnlyList<ItemKind> TopLevel { get; }

    /// <summary>The descriptor, <c>null</c> for a kind no handler registers.</summary>
    ItemKindDescriptor? Describe(ItemKind kind);

    /// <summary>The role, <c>null</c> for a kind no handler registers.</summary>
    ItemKindRole? RoleOf(ItemKind kind);

    /// <summary>The kind is registered and carries every bit of <paramref name="flag"/> (not <see cref="ItemKindFlags.None"/>).</summary>
    bool Has(ItemKind kind, ItemKindFlags flag);

    /// <summary>Kinds with one of <paramref name="roles"/>, in <see cref="All"/> order.</summary>
    IReadOnlyList<ItemKind> WithRole(params ItemKindRole[] roles);

    /// <summary>Kinds carrying every bit of <paramref name="flag"/> (not <see cref="ItemKindFlags.None"/>), in <see cref="All"/> order.</summary>
    IReadOnlyList<ItemKind> WithFlag(ItemKindFlags flag);

    /// <summary>Kinds with <paramref name="content"/>, in <see cref="All"/> order.</summary>
    IReadOnlyList<ItemKind> WithContent(ContentKind content);

    /// <summary>The descriptors a library type registers, in its order; empty for an unknown type or one without items.</summary>
    IReadOnlyList<ItemKindDescriptor> ForLibraryType(string libraryType);

    /// <summary>Library types with a kind of <paramref name="role"/>, ordinal by name.</summary>
    IReadOnlyList<string> LibraryTypesWith(ItemKindRole role);

    /// <summary>Library types with a kind carrying every bit of <paramref name="flag"/> (not <see cref="ItemKindFlags.None"/>), ordinal by name.</summary>
    IReadOnlyList<string> LibraryTypesWith(ItemKindFlags flag);
}
