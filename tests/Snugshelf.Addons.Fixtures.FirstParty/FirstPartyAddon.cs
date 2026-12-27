using Snugshelf.Addons.Abstractions;
using Snugshelf.Addons.Abstractions.Building;
using Snugshelf.Addons.Abstractions.Http;

namespace Snugshelf.Addons.Fixtures.FirstParty;

/// <summary>
/// Answers <c>GET ping</c> with the loaded version; refuses to configure while a file <see cref="FailMarker"/> lies in
/// the addon folder, so tests can make one packed version fail.
/// </summary>
public sealed class FirstPartyAddon : IAddon
{
    public const string FailMarker = "fail-configure";

    public void Configure(IAddonBuilder builder)
    {
        ArgumentNullException.ThrowIfNull(builder);
        if (File.Exists(Path.Combine(builder.Context.Folder, FailMarker)))
            throw new InvalidOperationException(FailMarker);

        var version = builder.Context.Version;
        builder.MapGet("ping", AddonEndpointPolicy.Api, AddonRateLimit.Api, _ => Task.FromResult(AddonResult.Json(new Ping(version))))
            .Produces<Ping>();
    }
}

public sealed record Ping(string Version);
