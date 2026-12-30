using System.Reflection;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Snugshelf.Addons.Abstractions.Building;
using Snugshelf.Addons.Abstractions.Metadata;

namespace Snugshelf.Addons.Nfo.Tests;

public sealed class NfoAddonTests
{
    [Fact]
    public void The_only_registration_is_the_singleton_provider_the_manifest_lists()
    {
        var builder = DispatchProxy.Create<IAddonBuilder, RecordingBuilder>();
        new NfoAddon().Configure(builder);
        var recorder = (RecordingBuilder)(object)builder;

        Assert.Equal([(nameof(IAddonBuilder.AddMetadataProvider), typeof(NfoMetadataProvider), "nfo")], recorder.Registrations);
        var service = Assert.Single(recorder.Services);
        Assert.Equal((typeof(NfoMetadataProvider), ServiceLifetime.Singleton), (service.ServiceType, service.Lifetime));

        var contributes = Assert.Single(Manifest().GetProperty("contributes").EnumerateObject());
        Assert.Equal("metadataProviders", contributes.Name);
        Assert.Equal(["nfo"], contributes.Value.EnumerateArray().Select(e => e.GetString()));
    }

    [Fact]
    public void The_manifest_names_the_addon_its_contract_range_and_its_entry_type()
    {
        var manifest = Manifest();
        var entry = manifest.GetProperty("entry");

        Assert.Equal(("snugshelf.nfo", ">=1.8 <2", 0),
            (manifest.GetProperty("id").GetString(), manifest.GetProperty("contract").GetString(), manifest.GetProperty("storeSchemaVersion").GetInt32()));
        Assert.Equal((typeof(NfoAddon).Assembly.GetName().Name + ".dll", typeof(NfoAddon).FullName),
            (entry.GetProperty("assembly").GetString(), entry.GetProperty("type").GetString()));
    }

    [Theory]
    [InlineData("en", "NFO files")]
    [InlineData("de", "NFO-Dateien")]
    public void The_provider_keeps_its_label(string language, string label)
    {
        var texts = JsonSerializer.Deserialize<Dictionary<string, string>>(
            File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "translations", language + ".json")))!;

        Assert.Equal(new KeyValuePair<string, string>("metadataProviders.nfo", label), Assert.Single(texts));
    }

    [Fact]
    public void The_provider_reads_files_and_its_keys_belong_to_tmdb()
    {
        IMetadataProvider provider = new NfoMetadataProvider();

        Assert.Equal(["movie", "show", "season", "episode"], provider.Kinds);
        Assert.Equal((true, true, "tmdb", false), (provider.IsActive, provider.ReadsFiles, provider.KeyOwner, provider.SupportsSearch));
        Assert.Empty(provider.IdentityKeys);
        Assert.Empty(provider.Orderings);
    }

    private static JsonElement Manifest()
    {
        using var manifest = JsonDocument.Parse(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "addon.json")));
        return manifest.RootElement.Clone();
    }

    /// <summary>Keeps every registration; its service collection is a real one.</summary>
    internal class RecordingBuilder : DispatchProxy
    {
        public ServiceCollection Services { get; } = [];

        public List<(string Method, Type Type, string Name)> Registrations { get; } = [];

        protected override object? Invoke(MethodInfo? targetMethod, object?[]? args)
        {
            if (targetMethod!.Name == "get_" + nameof(IAddonBuilder.Services))
                return Services;
            Registrations.Add((targetMethod.Name, targetMethod.GetGenericArguments()[0], (string)args![0]!));
            return null;
        }
    }
}
