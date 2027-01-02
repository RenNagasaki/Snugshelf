using System.Reflection;
using System.Text.Json;
using Snugshelf.Addons.Abstractions.Building;

namespace Snugshelf.Addons.Plex.Tests;

public sealed class PlexManifestTests
{
    [Fact]
    public void The_manifest_names_the_addon_its_contract_range_and_its_entry_type()
    {
        using var document = Manifest();
        var manifest = document.RootElement;
        var entry = manifest.GetProperty("entry");

        Assert.Equal(("snugshelf.plex", ">=1.11 <2", 1),
            (manifest.GetProperty("id").GetString(), manifest.GetProperty("contract").GetString(), manifest.GetProperty("storeSchemaVersion").GetInt32()));
        Assert.Equal((typeof(PlexAddon).Assembly.GetName().Name + ".dll", typeof(PlexAddon).FullName),
            (entry.GetProperty("assembly").GetString(), entry.GetProperty("type").GetString()));
    }

    [Fact]
    public void The_manifest_lists_exactly_what_the_addon_registers()
    {
        var builder = DispatchProxy.Create<IAddonBuilder, RecordingBuilder>();
        new PlexAddon().Configure(builder);
        var registered = ((RecordingBuilder)(object)builder).Calls
            .Where(c => !IsCapability(c.Method)).Select(c => $"{ListOf(c.Method)} {c.Arguments[0]}").ToList();
        using var document = Manifest();
        var listed = document.RootElement.GetProperty("contributes").EnumerateObject()
            .SelectMany(list => list.Value.EnumerateArray().Select(name => $"{list.Name} {name.GetString()}")).ToList();

        Assert.Equal(registered.Order(StringComparer.Ordinal), listed.Order(StringComparer.Ordinal));
    }

    [Theory]
    [InlineData("de")]
    [InlineData("en")]
    public void The_label_of_the_source_is_the_only_text(string language)
    {
        var texts = JsonSerializer.Deserialize<Dictionary<string, string>>(
            File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "translations", language + ".json")))!;

        Assert.Equal(new Dictionary<string, string> { ["importSources." + PlexNames.Source] = "Plex" }, texts);
    }

    /// <summary>The capabilities of an import source have no manifest list of their own.</summary>
    private static bool IsCapability(string method) => method is nameof(IAddonBuilder.AddImportWatchlists)
        or nameof(IAddonBuilder.AddImportAccountProfiles) or nameof(IAddonBuilder.AddImportSelfImport);

    private static string ListOf(string method) => method switch
    {
        nameof(IAddonBuilder.AddSetting) => "settings",
        nameof(IAddonBuilder.AddImportSource) => "importSources",
        _ => throw new InvalidOperationException($"{method} has no manifest list here."),
    };

    private static JsonDocument Manifest() => JsonDocument.Parse(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "addon.json")));
}
