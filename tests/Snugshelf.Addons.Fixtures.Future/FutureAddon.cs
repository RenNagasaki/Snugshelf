using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Snugshelf.Addons.Abstractions;
using Snugshelf.Addons.Abstractions.Building;
using Snugshelf.Addons.Abstractions.Http;

namespace Snugshelf.Addons.Fixtures.Future;

/// <summary>Uses Options so the compiled reference names the 11.0.0.0 assembly the host does not have.</summary>
public sealed class FutureAddon : IAddon
{
    public void Configure(IAddonBuilder builder)
    {
        ArgumentNullException.ThrowIfNull(builder);
        builder.Services.AddSingleton(Options.Create(new FutureOptions()));
        builder.MapGet("info", AddonEndpointPolicy.Api, AddonRateLimit.Api, _ => Task.FromResult(AddonResult.NoContent()));
    }
}

public sealed class FutureOptions
{
    public string Greeting { get; set; } = "future";
}
