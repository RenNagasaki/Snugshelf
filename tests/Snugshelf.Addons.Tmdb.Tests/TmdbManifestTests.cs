using System.Reflection;
using System.Text.Json;
using Snugshelf.Addons.Abstractions.Building;

namespace Snugshelf.Addons.Tmdb.Tests;

public sealed class TmdbManifestTests
{
    [Fact]
    public void The_manifest_names_the_addon_its_contract_range_and_its_entry_type()
    {
        using var document = Manifest();
        var manifest = document.RootElement;
        var entry = manifest.GetProperty("entry");

        Assert.Equal(("snugshelf.tmdb", ">=1.9 <2", 0),
            (manifest.GetProperty("id").GetString(), manifest.GetProperty("contract").GetString(), manifest.GetProperty("storeSchemaVersion").GetInt32()));
        Assert.Equal((typeof(TmdbAddon).Assembly.GetName().Name + ".dll", typeof(TmdbAddon).FullName),
            (entry.GetProperty("assembly").GetString(), entry.GetProperty("type").GetString()));
    }

    [Fact]
    public void The_manifest_lists_exactly_what_the_addon_registers()
    {
        var builder = DispatchProxy.Create<IAddonBuilder, RegistrationTests.RecordingBuilder>();
        new TmdbAddon().Configure(builder);
        var registered = ((RegistrationTests.RecordingBuilder)(object)builder).Calls.Select(c => $"{ListOf(c.Method)} {c.Arguments[0]}").ToList();
        using var document = Manifest();
        var listed = document.RootElement.GetProperty("contributes").EnumerateObject()
            .SelectMany(list => list.Value.EnumerateArray().Select(name => $"{list.Name} {name.GetString()}")).ToList();

        Assert.Equal(registered.Order(StringComparer.Ordinal), listed.Order(StringComparer.Ordinal));
    }

    [Theory]
    [InlineData("de")]
    [InlineData("en")]
    public void Every_label_of_the_providers_has_its_text_and_there_is_no_other(string language)
    {
        var tmdb = new TmdbFixture();
        var catalogue = new CatalogueFixture().Provider;
        IEnumerable<string> expected =
        [
            "metadataProviders.tmdb",
            .. tmdb.Provider.Orderings.Select(o => "metadataProviders.tmdb." + o.LabelKey),
            "catalogueProviders.tmdb",
            "catalogueProviders.tmdb." + catalogue.AttributionLabelKey,
            .. catalogue.Lists.Select(l => "catalogueGroups.tmdb." + l.GroupKey).Distinct(),
            .. catalogue.Lists.Select(l => "catalogueLists.tmdb." + l.LabelKey).Distinct(),
        ];

        var texts = JsonSerializer.Deserialize<Dictionary<string, string>>(
            File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "translations", language + ".json")))!;

        Assert.Equal(expected.Order(StringComparer.Ordinal), texts.Keys.Order(StringComparer.Ordinal));
        Assert.DoesNotContain(texts.Values, string.IsNullOrWhiteSpace);
    }

    private static string ListOf(string method) => method switch
    {
        nameof(IAddonBuilder.AddSetting) => "settings",
        nameof(IAddonBuilder.AddMetadataProvider) => "metadataProviders",
        nameof(IAddonBuilder.AddCatalogueProvider) => "catalogueProviders",
        nameof(IAddonBuilder.AddJob) => "jobs",
        nameof(IAddonBuilder.AddTimer) => "timers",
        _ => throw new InvalidOperationException($"{method} has no manifest list here."),
    };

    private static JsonDocument Manifest() => JsonDocument.Parse(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "addon.json")));
}
