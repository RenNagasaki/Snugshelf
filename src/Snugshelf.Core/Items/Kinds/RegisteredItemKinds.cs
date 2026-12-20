using Snugshelf.Core.Entities;
using Snugshelf.Core.Libraries;

namespace Snugshelf.Core.Items.Kinds;

/// <summary>
/// The <see cref="IItemKinds"/> singleton of the host: a facade over the frozen <see cref="ILibraryTypeRegistry"/>, so
/// every member throws <see cref="InvalidOperationException"/> before start step 8a froze the library types.
/// </summary>
public sealed class RegisteredItemKinds(ILibraryTypeRegistry registry) : IItemKinds
{
    private IItemKinds Kinds => registry.Kinds;

    public IReadOnlyList<ItemKind> All => Kinds.All;

    public IReadOnlyList<ItemKind> Playable => Kinds.Playable;

    public IReadOnlyList<ItemKind> Containers => Kinds.Containers;

    public IReadOnlyList<ItemKind> TopLevel => Kinds.TopLevel;

    public ItemKindDescriptor? Describe(ItemKind kind) => Kinds.Describe(kind);

    public ItemKindRole? RoleOf(ItemKind kind) => Kinds.RoleOf(kind);

    public bool Has(ItemKind kind, ItemKindFlags flag) => Kinds.Has(kind, flag);

    public IReadOnlyList<ItemKind> WithRole(params ItemKindRole[] roles) => Kinds.WithRole(roles);

    public IReadOnlyList<ItemKind> WithFlag(ItemKindFlags flag) => Kinds.WithFlag(flag);

    public IReadOnlyList<ItemKind> WithContent(ContentKind content) => Kinds.WithContent(content);

    public IReadOnlyList<ItemKindDescriptor> ForLibraryType(string libraryType) => Kinds.ForLibraryType(libraryType);

    public IReadOnlyList<string> LibraryTypesWith(ItemKindRole role) => Kinds.LibraryTypesWith(role);

    public IReadOnlyList<string> LibraryTypesWith(ItemKindFlags flag) => Kinds.LibraryTypesWith(flag);
}
