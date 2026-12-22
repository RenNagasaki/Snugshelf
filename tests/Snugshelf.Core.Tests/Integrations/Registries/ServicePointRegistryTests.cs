using Snugshelf.Core.Integrations.Registries;

namespace Snugshelf.Core.Tests.Integrations.Registries;

public class ServicePointRegistryTests
{
    private static ServicePointInfo Info(string addonId, string kind, bool builtIn = false, params string[] points) =>
        new(addonId, kind, points.Length == 0 ? [ServicePoints.RequestBackend] : points, ["movie"], builtIn, []);

    private static ServiceSnapshot Snapshot(string[]? backendAddons = null, string[]? managerAddons = null) =>
        new((backendAddons ?? []).ToHashSet(StringComparer.Ordinal), (managerAddons ?? []).ToHashSet(StringComparer.Ordinal));

    [Fact]
    public void Every_member_throws_before_the_freeze()
    {
        var registry = new RequestBackendRegistry();

        Assert.False(registry.IsFrozen);
        Assert.Equal("The request-backend registry is read before start step 8a froze it.",
            Assert.Throws<InvalidOperationException>(() => registry.All).Message);
        Assert.Throws<InvalidOperationException>(() => registry.Find("org.example.a", "shop"));
        Assert.Throws<InvalidOperationException>(() => registry.Available(ServiceSnapshot.None));
        Assert.Throws<InvalidOperationException>(() => registry.AvailableFor(ServiceSnapshot.None, "org.example.a", "shop", ServicePoints.RequestBackend));
    }

    [Fact]
    public void The_freeze_keeps_the_given_order_and_finds_by_addon_and_kind()
    {
        var registry = new MediaManagerRegistry();
        var builtIn = Info("snugshelf.arr", "sonarr", builtIn: true);
        var shop = Info("org.example.a", "shop");
        var other = Info("org.example.b", "shop");

        registry.Freeze([builtIn, shop, other]);

        Assert.True(registry.IsFrozen);
        Assert.Equal([builtIn, shop, other], registry.All);
        Assert.Same(other, registry.Find("org.example.b", "shop"));
        Assert.Null(registry.Find("org.example.b", "store"));
        Assert.Null(registry.Find("org.example.c", "shop"));
    }

    [Fact]
    public void A_second_freeze_and_a_kind_registered_twice_by_one_addon_throw()
    {
        var registry = new RequestBackendRegistry();
        Assert.Equal("The request-backend of kind 'shop' of org.example.a is registered twice.",
            Assert.Throws<InvalidOperationException>(() => registry.Freeze([Info("org.example.a", "shop"), Info("org.example.a", "shop")])).Message);
        Assert.False(registry.IsFrozen);

        registry.Freeze([Info("org.example.a", "shop")]);
        Assert.Equal("The request-backend registry is frozen already.",
            Assert.Throws<InvalidOperationException>(() => registry.Freeze([])).Message);
    }

    [Fact]
    public void Built_ins_are_always_available_and_addons_only_for_their_own_point_in_the_snapshot()
    {
        var registry = new RequestBackendRegistry();
        var builtIn = Info("snugshelf.arr", "radarr", builtIn: true);
        var a = Info("org.example.a", "shop");
        var b = Info("org.example.b", "shop");
        registry.Freeze([builtIn, a, b]);

        Assert.Equal([builtIn], registry.Available(ServiceSnapshot.None));
        Assert.Equal([builtIn, b], registry.Available(Snapshot(backendAddons: ["org.example.b"])));
        Assert.Equal([builtIn], registry.Available(Snapshot(managerAddons: ["org.example.a", "org.example.b"])));
    }

    [Fact]
    public void A_row_counts_only_with_the_point_stored_a_registered_kind_and_an_available_addon()
    {
        var registry = new MediaManagerRegistry();
        var shop = Info("org.example.a", "shop", points: [ServicePoints.RequestBackend, ServicePoints.MediaManager]);
        registry.Freeze([shop]);
        var available = Snapshot(managerAddons: ["org.example.a"]);

        Assert.Same(shop, registry.AvailableFor(available, "org.example.a", "shop", "request-backend,media-manager"));
        Assert.Same(shop, registry.AvailableFor(available, "org.example.a", "shop", "media-manager"));
        Assert.Null(registry.AvailableFor(available, "org.example.a", "shop", "request-backend"));
        Assert.Null(registry.AvailableFor(available, "org.example.a", "shop", ""));
        Assert.Null(registry.AvailableFor(available, "org.example.a", "store", "media-manager"));
        Assert.Null(registry.AvailableFor(Snapshot(backendAddons: ["org.example.a"]), "org.example.a", "shop", "media-manager"));
    }

    [Theory]
    [InlineData("request-backend,media-manager", "request-backend,media-manager")]
    [InlineData("media-manager,request-backend", "request-backend,media-manager")]
    [InlineData(" media-manager , media-manager,", "media-manager")]
    [InlineData("request-backend,library-type", "request-backend")]
    [InlineData("", "")]
    [InlineData(null, "")]
    public void Stored_points_parse_to_the_known_points_and_format_in_canonical_order(string? stored, string expected)
    {
        Assert.Equal(expected, ServicePoints.Format(ServicePoints.Parse(stored)));
    }

    [Fact]
    public void Has_reads_one_point_of_a_stored_value()
    {
        Assert.Equal((true, false), (ServicePoints.Has("media-manager", ServicePoints.MediaManager), ServicePoints.Has("media-manager", ServicePoints.RequestBackend)));
        Assert.False(ServicePoints.Has("request-backend-x", ServicePoints.RequestBackend));
    }
}
