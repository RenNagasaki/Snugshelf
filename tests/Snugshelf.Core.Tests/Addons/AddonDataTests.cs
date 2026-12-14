using Snugshelf.Core.Entities;

namespace Snugshelf.Core.Tests.Addons;

public sealed class AddonDataTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 14, 12, 0, 0, TimeSpan.Zero);
    private static readonly Guid Library = Guid.NewGuid();
    private static readonly Guid Item = Guid.NewGuid();
    private static readonly Guid User = Guid.NewGuid();

    public static TheoryData<AddonDataScope, Guid?, Guid?, Guid?> Matching => new()
    {
        { AddonDataScope.Global, null, null, null },
        { AddonDataScope.Library, Library, null, null },
        { AddonDataScope.Item, null, Item, null },
        { AddonDataScope.User, null, null, User },
        { AddonDataScope.UserItem, null, Item, User },
    };

    public static TheoryData<AddonDataScope, Guid?, Guid?, Guid?> Mismatching => new()
    {
        { AddonDataScope.Global, null, null, User },
        { AddonDataScope.Library, null, null, null },
        { AddonDataScope.Library, Library, Item, null },
        { AddonDataScope.Item, null, null, null },
        { AddonDataScope.Item, null, Item, User },
        { AddonDataScope.User, Library, null, User },
        { AddonDataScope.UserItem, null, null, User },
        { AddonDataScope.UserItem, null, Item, null },
    };

    [Theory]
    [MemberData(nameof(Matching))]
    public void Create_keeps_the_ids_of_a_matching_scope(AddonDataScope scope, Guid? library, Guid? item, Guid? user)
    {
        var row = AddonData.Create("org.example.audiobooks", scope, "progress", "{}", Now, library, item, user);

        Assert.Equal((scope, library, item, user, "progress", Now), (row.Scope, row.LibraryId, row.ItemId, row.UserId, row.Key, row.UpdatedAt));
    }

    [Theory]
    [MemberData(nameof(Mismatching))]
    public void Create_refuses_ids_that_do_not_match_the_scope(AddonDataScope scope, Guid? library, Guid? item, Guid? user)
    {
        Assert.Throws<ArgumentException>(() => AddonData.Create("org.example.audiobooks", scope, "progress", "{}", Now, library, item, user));
    }

    [Fact]
    public void Create_refuses_a_key_over_200_characters_and_accepts_exactly_200()
    {
        AddonData.Create("org.example.audiobooks", AddonDataScope.Global, new string('k', 200), "{}", Now);

        Assert.Throws<ArgumentException>(() => AddonData.Create("org.example.audiobooks", AddonDataScope.Global, new string('k', 201), "{}", Now));
    }

    [Theory]
    [InlineData(AddonDataScope.Global, "global")]
    [InlineData(AddonDataScope.Library, "library")]
    [InlineData(AddonDataScope.Item, "item")]
    [InlineData(AddonDataScope.User, "user")]
    [InlineData(AddonDataScope.UserItem, "user-item")]
    public void Scope_names_follow_the_spec_and_round_trip(AddonDataScope scope, string name)
    {
        Assert.Equal((name, scope), (AddonDataScopeNames.ToName(scope), AddonDataScopeNames.FromName(name)));
    }

    [Theory]
    [InlineData(AddonStatus.Loaded, "loaded")]
    [InlineData(AddonStatus.Failed, "failed")]
    [InlineData(AddonStatus.Disabled, "disabled")]
    [InlineData(AddonStatus.Missing, "missing")]
    public void Status_names_follow_the_spec_and_round_trip(AddonStatus status, string name)
    {
        Assert.Equal((name, status), (AddonStatusNames.ToName(status), AddonStatusNames.FromName(name)));
    }

    [Fact]
    public void Unknown_stored_names_are_refused()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => AddonDataScopeNames.FromName("UserItem"));
        Assert.Throws<ArgumentOutOfRangeException>(() => AddonStatusNames.FromName("Loaded"));
    }
}
