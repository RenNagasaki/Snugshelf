using System.Runtime.Loader;
using Humanizer;
using Snugshelf.Addons.Abstractions;
using Snugshelf.Addons.Abstractions.Building;
using Snugshelf.Addons.Abstractions.Http;

namespace Snugshelf.Addons.Fixtures;

/// <summary>
/// The load-context probe of the fixtures Old and New (ADDONS.md 11): both carry their own version of the conflict
/// library Humanizer.Core and report where it and the contract assembly were loaded from.
/// </summary>
public sealed class ConflictAddon : IAddon
{
    public void Configure(IAddonBuilder builder)
    {
        ArgumentNullException.ThrowIfNull(builder);
        builder.MapGet("info", AddonEndpointPolicy.Api, AddonRateLimit.Api, _ => Task.FromResult(AddonResult.Json(Describe(builder.Context.Id))))
            .Produces<ConflictInfo>();
    }

    private static ConflictInfo Describe(string addonId)
    {
        var library = typeof(StringHumanizeExtensions).Assembly;
        var contract = typeof(IAddon).Assembly;
        return new ConflictInfo(
            addonId,
            library.GetName().Version?.ToString() ?? "",
            AssemblyLoadContext.GetLoadContext(library)?.Name ?? "",
            contract.ManifestModule.ModuleVersionId,
            AssemblyLoadContext.GetLoadContext(contract)?.Name ?? "",
            "conflict_library_probe".Humanize());
    }
}

/// <param name="AddonId">The id the host gave the addon.</param>
/// <param name="LibraryVersion">Assembly version of Humanizer as loaded for this addon.</param>
/// <param name="LibraryLoadContext">Name of the load context that holds Humanizer.</param>
/// <param name="AbstractionsMvid">MVID of the loaded <c>Snugshelf.Addons.Abstractions</c>.</param>
/// <param name="AbstractionsLoadContext">Name of the load context that holds the contract (the host's: <c>Default</c>).</param>
/// <param name="Humanized">A call into the library, so the reference is real.</param>
public sealed record ConflictInfo(
    string AddonId,
    string LibraryVersion,
    string LibraryLoadContext,
    Guid AbstractionsMvid,
    string AbstractionsLoadContext,
    string Humanized);
