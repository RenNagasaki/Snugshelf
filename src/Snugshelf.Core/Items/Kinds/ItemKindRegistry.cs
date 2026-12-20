using Snugshelf.Core.Entities;
using Snugshelf.Core.Libraries;

namespace Snugshelf.Core.Items.Kinds;

/// <summary>
/// <see cref="IItemKinds"/> from the library type handlers (D165), built once by the frozen <see cref="ILibraryTypeRegistry"/>. Item kinds are not
/// namespaced: a kind registered twice with different descriptors throws naming both library types, the same descriptor
/// twice is accepted.
/// </summary>
public sealed class ItemKindRegistry : IItemKinds
{
    private readonly Dictionary<ItemKind, ItemKindDescriptor> _descriptors = [];
    private readonly Dictionary<string, ItemKindDescriptor[]> _byLibraryType = new(StringComparer.Ordinal);

    public ItemKindRegistry(IEnumerable<ILibraryTypeHandler> handlers)
    {
        ArgumentNullException.ThrowIfNull(handlers);
        var owners = new Dictionary<ItemKind, string>();
        var perType = new Dictionary<string, List<ItemKindDescriptor>>(StringComparer.Ordinal);
        foreach (var handler in handlers)
        {
            var list = perType.TryGetValue(handler.LibraryType, out var existing) ? existing : perType[handler.LibraryType] = [];
            foreach (var descriptor in handler.Kinds)
            {
                ArgumentNullException.ThrowIfNull(descriptor);
                if (!ItemKind.IsValidName(descriptor.Kind.Value))
                    throw new InvalidOperationException(
                        $"Library type '{handler.LibraryType}' registers the item kind '{descriptor.Kind.Value}', which breaks the name rule "
                        + "(lowercase letters, digits and hyphens, at most 32).");
                if (_descriptors.TryGetValue(descriptor.Kind, out var known))
                {
                    if (known != descriptor)
                        throw new InvalidOperationException(
                            $"Item kind '{descriptor.Kind.Value}' is registered with different descriptors by library types "
                            + $"'{owners[descriptor.Kind]}' and '{handler.LibraryType}'.");
                }
                else
                {
                    _descriptors[descriptor.Kind] = descriptor;
                    owners[descriptor.Kind] = handler.LibraryType;
                }
                if (!list.Contains(descriptor))
                    list.Add(descriptor);
            }
        }
        foreach (var (type, list) in perType)
            _byLibraryType[type] = [.. list];

        All = [.. _descriptors.Values
            .OrderBy(d => d.Flags.HasFlag(ItemKindFlags.Listed) ? 0 : 1)
            .ThenBy(d => d.Role)
            .ThenBy(d => d.Kind.Value, StringComparer.Ordinal)
            .Select(d => d.Kind)];
        Playable = Select(d => d.Role.IsPlayable());
        Containers = Select(d => d.Role.IsContainer());
        TopLevel = Select(d => d.Role.IsTopLevel());
    }

    public IReadOnlyList<ItemKind> All { get; }

    public IReadOnlyList<ItemKind> Playable { get; }

    public IReadOnlyList<ItemKind> Containers { get; }

    public IReadOnlyList<ItemKind> TopLevel { get; }

    public ItemKindDescriptor? Describe(ItemKind kind) => _descriptors.GetValueOrDefault(kind);

    public ItemKindRole? RoleOf(ItemKind kind) => Describe(kind)?.Role;

    public bool Has(ItemKind kind, ItemKindFlags flag)
    {
        RequireFlag(flag);
        return Describe(kind) is { } descriptor && (descriptor.Flags & flag) == flag;
    }

    public IReadOnlyList<ItemKind> WithRole(params ItemKindRole[] roles)
    {
        ArgumentNullException.ThrowIfNull(roles);
        return Select(d => roles.Contains(d.Role));
    }

    public IReadOnlyList<ItemKind> WithFlag(ItemKindFlags flag)
    {
        RequireFlag(flag);
        return Select(d => (d.Flags & flag) == flag);
    }

    public IReadOnlyList<ItemKind> WithContent(ContentKind content) => Select(d => d.ContentKind == content);

    public IReadOnlyList<ItemKindDescriptor> ForLibraryType(string libraryType)
    {
        ArgumentNullException.ThrowIfNull(libraryType);
        return _byLibraryType.TryGetValue(libraryType, out var descriptors) ? descriptors : [];
    }

    public IReadOnlyList<string> LibraryTypesWith(ItemKindRole role) => TypesWhere(d => d.Role == role);

    public IReadOnlyList<string> LibraryTypesWith(ItemKindFlags flag)
    {
        RequireFlag(flag);
        return TypesWhere(d => (d.Flags & flag) == flag);
    }

    private ItemKind[] Select(Func<ItemKindDescriptor, bool> predicate) => [.. All.Where(k => predicate(_descriptors[k]))];

    private string[] TypesWhere(Func<ItemKindDescriptor, bool> predicate) =>
        [.. _byLibraryType.Where(t => t.Value.Any(predicate)).Select(t => t.Key).Order(StringComparer.Ordinal)];

    private static void RequireFlag(ItemKindFlags flag)
    {
        if (flag == ItemKindFlags.None)
            throw new ArgumentOutOfRangeException(nameof(flag), flag, "A flag query needs at least one flag.");
    }
}
