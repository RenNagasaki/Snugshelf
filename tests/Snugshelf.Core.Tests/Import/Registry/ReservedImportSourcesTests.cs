using Snugshelf.Core.Import.Registry;

namespace Snugshelf.Core.Tests.Import.Registry;

public class ReservedImportSourcesTests
{
    [Theory]
    [InlineData("snugshelf.plex", "plex", "plex")]
    [InlineData("snugshelf.plex", "other", "snugshelf.plex:other")]
    [InlineData("snugshelf.plexus", "plex", "snugshelf.plexus:plex")]
    [InlineData("org.example.media", "plex", "org.example.media:plex")]
    [InlineData("org.example.media", "shelf", "org.example.media:shelf")]
    public void Only_the_reserved_name_of_its_own_addon_gets_the_bare_type(string addonId, string name, string type)
    {
        Assert.Equal(type, ReservedImportSources.TypeOf(addonId, name));
    }

    [Theory]
    [InlineData("snugshelf.plex", "plex", false, "types.plex")]
    [InlineData("snugshelf.plex", "plex", true, "types.plex")]
    [InlineData("snugshelf.fake", "fake", true, "types.fake")]
    [InlineData("snugshelf.plex", "snugshelf.plex:other", false, "importSources.other")]
    [InlineData("org.example.media", "org.example.media:plex", false, "importSources.plex")]
    public void The_label_key_of_a_built_in_and_a_reserved_type_is_the_webuis_and_of_any_other_the_addons(string addonId, string type, bool builtIn, string labelKey)
    {
        Assert.Equal(labelKey, ReservedImportSources.LabelKey(new ImportSourceTypeInfo(addonId, type, builtIn, [])));
    }

    [Fact]
    public void The_types_of_an_addon_are_its_prefix_and_its_reserved_types()
    {
        Assert.Equal(("snugshelf.plex:", "org.example.media:"),
            (ReservedImportSources.TypePrefix("snugshelf.plex"), ReservedImportSources.TypePrefix("org.example.media")));
        Assert.Equal(["plex"], ReservedImportSources.TypesOf("snugshelf.plex"));
        Assert.Empty(ReservedImportSources.TypesOf("org.example.media"));
        Assert.Empty(ReservedImportSources.TypesOf("plex"));
    }

    [Theory]
    [InlineData("plex", true)]
    [InlineData("Plex", false)]
    [InlineData("snugshelf.plex:plex", false)]
    public void Only_the_exact_bare_type_is_reserved(string type, bool reserved)
    {
        Assert.Equal(reserved, ReservedImportSources.IsReserved(type));
    }
}
