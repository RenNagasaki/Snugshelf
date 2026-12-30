using System.Text.Json;

namespace Snugshelf.Addons.Arr.Tests;

public sealed class ArrManifestTests
{
    [Fact]
    public void The_manifest_names_the_addon_its_contract_range_and_its_entry_type()
    {
        using var document = JsonDocument.Parse(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "addon.json")));
        var manifest = document.RootElement;
        var entry = manifest.GetProperty("entry");

        Assert.Equal(("snugshelf.arr", ">=1.10 <2", 0),
            (manifest.GetProperty("id").GetString(), manifest.GetProperty("contract").GetString(), manifest.GetProperty("storeSchemaVersion").GetInt32()));
        Assert.Equal((typeof(ArrAddon).Assembly.GetName().Name + ".dll", typeof(ArrAddon).FullName),
            (entry.GetProperty("assembly").GetString(), entry.GetProperty("type").GetString()));
    }
}
