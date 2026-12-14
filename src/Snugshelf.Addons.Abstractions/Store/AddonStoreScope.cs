namespace Snugshelf.Addons.Abstractions.Store;

/// <summary>The five scopes of the addon store (ADDONS.md 6.2); a scope decides which core deletion removes a row.</summary>
public enum AddonStoreScope
{
    /// <summary>One value per addon; stays until the addon deletes it.</summary>
    Global,

    /// <summary>Per library; deleted with the library.</summary>
    Library,

    /// <summary>Per item; deleted with the item's purge, merged by the merge policy.</summary>
    Item,

    /// <summary>Per user; deleted with the user, part of the user's export.</summary>
    User,

    /// <summary>Per user and item; deleted with either, merged by the merge policy, part of the user's export.</summary>
    UserItem,
}
