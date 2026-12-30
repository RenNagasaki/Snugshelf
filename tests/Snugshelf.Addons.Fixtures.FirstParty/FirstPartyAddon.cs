using Snugshelf.Addons.Abstractions;
using Snugshelf.Addons.Abstractions.Building;
using Snugshelf.Addons.Abstractions.Http;
using Snugshelf.Addons.Abstractions.Security;

namespace Snugshelf.Addons.Fixtures.FirstParty;

/// <summary>
/// Answers <c>GET ping</c> with the loaded version and <c>GET problem</c> with the asked problem; refuses to configure while a file <see cref="FailMarker"/> lies in
/// the addon folder, so tests can make one packed version fail. Operations of the server: <see cref="FixtureOperations"/>,
/// a catalogue provider on request: <see cref="ShelfCatalogue"/>.
/// Two CSP sources apply while a library of <see cref="ShelvesLibraryType"/> exists.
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
        builder.MapGet("problem", AddonEndpointPolicy.Api, AddonRateLimit.Api, FixtureOperations.GetProblemAsync);
        FixtureOperations.Register(builder);
        ShelfCatalogue.Register(builder);

        builder.AddLibraryType<ShelvesLibraryType>(ShelvesLibraryType.Name);
        var firstParty = (IFirstPartyBuilder)builder;
        firstParty.AddLibraryCspSource(ShelvesLibraryType.Name, AddonCspDirective.ImgSrc, "covers.example.org");
        firstParty.AddLibraryCspSource(ShelvesLibraryType.Name, AddonCspDirective.FrameSrc, "reader.example.org");
    }
}

public sealed record Ping(string Version);
