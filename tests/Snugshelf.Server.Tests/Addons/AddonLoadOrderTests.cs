using Snugshelf.Server.Addons.Loading;

namespace Snugshelf.Server.Tests.Addons;

/// <summary>The load order of ADDONS.md 4.2: <c>snugshelf.*</c> first, each group in ordinal id order.</summary>
public sealed class AddonLoadOrderTests
{
    [Fact]
    public void First_party_ids_come_first_and_each_group_is_ordinal()
    {
        string[] ids = ["snugshelfish.a", "org.example.b", "snugshelf.video", "zoo.last", "org.example-x.a", "snugshelf.arr", "com.example.a"];

        Assert.Equal(
            ["snugshelf.arr", "snugshelf.video", "com.example.a", "org.example-x.a", "org.example.b", "snugshelfish.a", "zoo.last"],
            ids.Order(AddonLoadOrder.Instance));
    }
}
