using Snugshelf.Addons.Abstractions.Store;

namespace Snugshelf.Addons.Abstractions.Tests;

public sealed class AddonStoreTargetTests
{
    private static readonly Guid LibraryId = Guid.Parse("00000000-0000-0000-0000-00000000000a");
    private static readonly Guid ItemId = Guid.Parse("00000000-0000-0000-0000-00000000000b");
    private static readonly Guid UserId = Guid.Parse("00000000-0000-0000-0000-00000000000c");

    public static TheoryData<string, AddonStoreScope, Guid?, Guid?, Guid?> Targets => new()
    {
        { "global", AddonStoreScope.Global, null, null, null },
        { "library", AddonStoreScope.Library, LibraryId, null, null },
        { "item", AddonStoreScope.Item, null, ItemId, null },
        { "user", AddonStoreScope.User, null, null, UserId },
        { "user-item", AddonStoreScope.UserItem, null, ItemId, UserId },
    };

    [Theory]
    [MemberData(nameof(Targets))]
    public void Each_scope_carries_exactly_its_ids(string factory, AddonStoreScope scope, Guid? libraryId, Guid? itemId, Guid? userId)
    {
        var target = factory switch
        {
            "global" => AddonStoreTarget.Global(),
            "library" => AddonStoreTarget.Library(LibraryId),
            "item" => AddonStoreTarget.Item(ItemId),
            "user" => AddonStoreTarget.User(UserId),
            _ => AddonStoreTarget.UserItem(UserId, ItemId),
        };

        Assert.Equal((scope, libraryId, itemId, userId), (target.Scope, target.LibraryId, target.ItemId, target.UserId));
    }

    [Fact]
    public void Refuses_empty_ids()
    {
        Assert.Throws<ArgumentException>(() => AddonStoreTarget.Library(Guid.Empty));
        Assert.Throws<ArgumentException>(() => AddonStoreTarget.Item(Guid.Empty));
        Assert.Throws<ArgumentException>(() => AddonStoreTarget.User(Guid.Empty));
        Assert.Throws<ArgumentException>(() => AddonStoreTarget.UserItem(UserId, Guid.Empty));
        Assert.Throws<ArgumentException>(() => AddonStoreTarget.UserItem(Guid.Empty, ItemId));
    }

    [Fact]
    public void Targets_with_the_same_ids_are_equal()
    {
        Assert.Equal(AddonStoreTarget.UserItem(UserId, ItemId), AddonStoreTarget.UserItem(UserId, ItemId));
        Assert.NotEqual(AddonStoreTarget.Item(ItemId), AddonStoreTarget.UserItem(UserId, ItemId));
    }
}
