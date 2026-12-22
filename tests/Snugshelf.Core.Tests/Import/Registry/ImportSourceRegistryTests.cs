using Snugshelf.Core.Import.Registry;

namespace Snugshelf.Core.Tests.Import.Registry;

public class ImportSourceRegistryTests
{
    private static ImportSourceTypeInfo Info(string addonId, string type, bool builtIn = false, params string[] capabilities) =>
        new(addonId, type, builtIn, capabilities);

    private static ImportSourceSnapshot Snapshot(params string[] addons) => new(addons.ToHashSet(StringComparer.Ordinal));

    [Fact]
    public void Every_member_throws_before_the_freeze()
    {
        var registry = new ImportSourceRegistry();

        Assert.False(registry.IsFrozen);
        Assert.Equal("The import source registry is read before start step 8a froze it.",
            Assert.Throws<InvalidOperationException>(() => registry.All).Message);
        Assert.Throws<InvalidOperationException>(() => registry.Find("plex"));
        Assert.Throws<InvalidOperationException>(() => registry.Available(ImportSourceSnapshot.None));
        Assert.Throws<InvalidOperationException>(() => registry.AvailableFor(ImportSourceSnapshot.None, "plex"));
    }

    [Fact]
    public void The_freeze_keeps_the_given_order_and_finds_by_type()
    {
        var registry = new ImportSourceRegistry();
        var builtIn = Info("snugshelf.plex", "plex", builtIn: true, ImportSourceCapabilities.Watchlists);
        var a = Info("org.example.a", "org.example.a:shelf");
        var b = Info("org.example.b", "org.example.b:shelf");

        registry.Freeze([builtIn, a, b]);

        Assert.True(registry.IsFrozen);
        Assert.Equal([builtIn, a, b], registry.All);
        Assert.Same(b, registry.Find("org.example.b:shelf"));
        Assert.Null(registry.Find("shelf"));
        Assert.Null(registry.Find("PLEX"));
    }

    [Fact]
    public void A_type_registered_twice_an_unknown_capability_and_a_second_freeze_throw()
    {
        var registry = new ImportSourceRegistry();
        Assert.Equal("The import source type 'org.example.a:shelf' is registered twice.",
            Assert.Throws<InvalidOperationException>(() => registry.Freeze(
                [Info("org.example.a", "org.example.a:shelf"), Info("org.example.a", "org.example.a:shelf")])).Message);
        Assert.Equal("The import source type 'org.example.a:shelf' of org.example.a names the unknown capability 'history'.",
            Assert.Throws<InvalidOperationException>(() => registry.Freeze([Info("org.example.a", "org.example.a:shelf", false, "history")])).Message);
        Assert.False(registry.IsFrozen);

        registry.Freeze([Info("org.example.a", "org.example.a:shelf")]);
        Assert.Equal("The import source registry is frozen already.",
            Assert.Throws<InvalidOperationException>(() => registry.Freeze([])).Message);
    }

    [Fact]
    public void Built_ins_are_always_available_and_addons_only_when_the_snapshot_lists_them()
    {
        var registry = new ImportSourceRegistry();
        var builtIn = Info("snugshelf.plex", "plex", builtIn: true);
        var a = Info("org.example.a", "org.example.a:shelf");
        var b = Info("org.example.b", "org.example.b:shelf");
        registry.Freeze([builtIn, a, b]);
        var onlyB = Snapshot("org.example.b");

        Assert.Equal([builtIn], registry.Available(ImportSourceSnapshot.None));
        Assert.Equal([builtIn, b], registry.Available(onlyB));
        Assert.Same(builtIn, registry.AvailableFor(ImportSourceSnapshot.None, "plex"));
        Assert.Same(b, registry.AvailableFor(onlyB, "org.example.b:shelf"));
        Assert.Null(registry.AvailableFor(onlyB, "org.example.a:shelf"));
        Assert.Null(registry.AvailableFor(onlyB, "org.example.c:shelf"));
    }

    [Theory]
    [InlineData(false, false, false, "")]
    [InlineData(true, false, false, "watchlists")]
    [InlineData(false, true, true, "accountProfiles,selfImport")]
    [InlineData(true, true, true, "watchlists,accountProfiles,selfImport")]
    public void Capabilities_come_in_canonical_order(bool watchlists, bool profiles, bool selfImport, string expected)
    {
        var capabilities = ImportSourceCapabilities.Of(watchlists, profiles, selfImport);

        Assert.Equal(expected, string.Join(',', capabilities));
        var info = Info("org.example.a", "org.example.a:shelf", false, [.. capabilities]);
        Assert.Equal(watchlists, info.Has(ImportSourceCapabilities.Watchlists));
        Assert.Equal(selfImport, info.Has(ImportSourceCapabilities.SelfImport));
    }

    [Theory]
    [InlineData("watchlists", true)]
    [InlineData("accountProfiles", true)]
    [InlineData("selfImport", true)]
    [InlineData("SelfImport", false)]
    [InlineData("", false)]
    [InlineData(null, false)]
    public void Only_the_three_capability_names_count(string? value, bool expected) =>
        Assert.Equal(expected, ImportSourceCapabilities.IsCapability(value));
}
