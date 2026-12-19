using System.Reflection;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;

namespace Spike.Addons.Abstractions;

public interface IAddon
{
    void Configure(IAddonBuilder builder);
}

public interface IAddonBuilder
{
    IServiceCollection Services { get; }

    IItemQuery Items { get; }
}

public interface IItemQuery
{
    IAsyncEnumerable<ItemSummary> VisibleItemsAsync(Guid viewerId, CancellationToken cancellationToken);
}

public sealed record ItemSummary(Guid Id, string Title, string Kind);

public sealed record SampleValue(string Name, int Count);

public sealed class SampleOptions
{
    public string Greeting { get; set; } = "";
}

public interface IAddonProbe
{
    Assembly NewtonsoftAssembly { get; }

    string SerializeSample(SampleValue value);

    Task<IReadOnlyList<string>> ReadTitlesAsync(Guid viewerId, CancellationToken cancellationToken);

    IOptions<SampleOptions> Options { get; }

    JsonSerializerOptions JsonOptions { get; }

    IReadOnlyList<Assembly> SharedAssemblies { get; }
}
