namespace Snugshelf.Addons.Abstractions.Store;

/// <summary>A scope with exactly the ids it needs; build one through the static factories.</summary>
public readonly record struct AddonStoreTarget
{
    private AddonStoreTarget(AddonStoreScope scope, Guid? libraryId, Guid? itemId, Guid? userId)
    {
        Scope = scope;
        LibraryId = libraryId;
        ItemId = itemId;
        UserId = userId;
    }

    public AddonStoreScope Scope { get; }

    public Guid? LibraryId { get; }

    public Guid? ItemId { get; }

    public Guid? UserId { get; }

    public static AddonStoreTarget Global() => new(AddonStoreScope.Global, null, null, null);

    public static AddonStoreTarget Library(Guid libraryId) => new(AddonStoreScope.Library, NotEmpty(libraryId, nameof(libraryId)), null, null);

    public static AddonStoreTarget Item(Guid itemId) => new(AddonStoreScope.Item, null, NotEmpty(itemId, nameof(itemId)), null);

    public static AddonStoreTarget User(Guid userId) => new(AddonStoreScope.User, null, null, NotEmpty(userId, nameof(userId)));

    public static AddonStoreTarget UserItem(Guid userId, Guid itemId) =>
        new(AddonStoreScope.UserItem, null, NotEmpty(itemId, nameof(itemId)), NotEmpty(userId, nameof(userId)));

    private static Guid NotEmpty(Guid id, string name) =>
        id == Guid.Empty ? throw new ArgumentException("An empty id is no store target.", name) : id;
}
