using System.Reflection;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.Primitives;
using Newtonsoft.Json;
using Spike.Addons.Abstractions;

namespace Spike.Addon;

public sealed class SpikeAddon : IAddon
{
    public void Configure(IAddonBuilder builder)
    {
        ArgumentNullException.ThrowIfNull(builder);
#if FUTURE
        if (ContractInfo.Version.Length == 0)
            throw new InvalidOperationException("unreachable");
#endif
        var items = builder.Items;
        builder.Services.AddOptions<SampleOptions>().Configure(o => o.Greeting = AddonInfo.Name);
        builder.Services.AddSingleton<IAddonProbe>(sp => new Probe(items, sp.GetRequiredService<IOptions<SampleOptions>>()));
    }
}

internal sealed class Probe(IItemQuery items, IOptions<SampleOptions> options) : IAddonProbe
{
    public Assembly NewtonsoftAssembly => typeof(JsonConvert).Assembly;

    public string SerializeSample(SampleValue value) => JsonConvert.SerializeObject(value);

    public async Task<IReadOnlyList<string>> ReadTitlesAsync(Guid viewerId, CancellationToken cancellationToken)
    {
        var titles = new List<string>();
        await foreach (var item in items.VisibleItemsAsync(viewerId, cancellationToken))
            titles.Add(item.Title);
        return titles;
    }

    public IOptions<SampleOptions> Options => options;

    public JsonSerializerOptions JsonOptions { get; } = new();

    public IReadOnlyList<Assembly> SharedAssemblies =>
        [typeof(IServiceCollection).Assembly, typeof(IOptions<>).Assembly, typeof(StringValues).Assembly, typeof(JsonSerializerOptions).Assembly];
}
