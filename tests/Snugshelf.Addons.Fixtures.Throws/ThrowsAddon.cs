using Snugshelf.Addons.Abstractions;
using Snugshelf.Addons.Abstractions.Building;
using Snugshelf.Addons.Abstractions.Http;

namespace Snugshelf.Addons.Fixtures.Throws;

/// <summary>Registers an endpoint and a job, then throws: none of them may reach the host registries.</summary>
public sealed class ThrowsAddon : IAddon
{
    public const string Message = "The Throws fixture refuses to configure.";

    public void Configure(IAddonBuilder builder)
    {
        ArgumentNullException.ThrowIfNull(builder);
        builder.MapGet("info", AddonEndpointPolicy.Api, AddonRateLimit.Api, _ => Task.FromResult(AddonResult.NoContent()));
        builder.AddJob<NeverRunJob>("never");
        throw new InvalidOperationException(Message);
    }
}
