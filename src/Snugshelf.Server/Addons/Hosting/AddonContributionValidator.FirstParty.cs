using Snugshelf.Server.Addons.FirstParty;
using Snugshelf.Server.Addons.Legacy;
using Snugshelf.Server.Addons.Loading;

namespace Snugshelf.Server.Addons.Hosting;

/// <summary>The checks of <c>IFirstPartyBuilder</c> (contract 1.8.0): legacy operations and CSP sources of library types.</summary>
public static partial class AddonContributionValidator
{
    private static void CheckFirstPartyOnly(AddonManifest manifest, AddonContributions contributions)
    {
        if (FirstPartyBundleContents.IsFirstPartyId(manifest.Id))
            return;
        if (contributions.LegacyOperations.FirstOrDefault() is { } operation)
            Fail($"legacy operation '{operation.OperationId}': only a first-party addon ({AddonManifestParser.ReservedIdPrefix}*) answers operations of the server.");
        if (contributions.LibraryCspSources.FirstOrDefault() is { } source)
            Fail($"library CSP source '{source.Source.Host}': only a first-party addon ({AddonManifestParser.ReservedIdPrefix}*) adds sources to every page.");
    }

    private static void CheckLegacyOperations(string addonId, IReadOnlyList<AddonLegacyOperationRegistration> operations, ILegacyOperations legacy)
    {
        var declared = legacy.For(addonId);
        if (operations.FirstOrDefault(o => !declared.Contains(o.OperationId)) is { } unknown)
            Fail($"legacy operation '{unknown.OperationId}': the server does not declare it for this addon.");
        Unique("legacy operation", operations.Select(o => o.OperationId));
    }

    private static void CheckLibraryCspSources(IReadOnlyList<AddonLibraryCspSource> sources, IReadOnlyList<AddonLibraryType> libraryTypes)
    {
        foreach (var source in sources)
        {
            CheckCspSource("library CSP source", source.Source);
            if (libraryTypes.All(t => t.Name != source.LibraryType))
                Fail($"library CSP source '{source.Source}' for '{source.LibraryType}': the library type is not one of this addon's.");
        }
        Unique("library CSP source", sources.Select(s => s.LibraryType + ": " + s.Source));
    }

    private static void CheckCspSource(string what, AddonCspSource source)
    {
        if (!Enum.IsDefined(source.Directive))
            Fail($"{what} '{source.Host}': directive {source.Directive} is unknown.");
        if (!IsCspHost(source.Host))
            Fail($"{what} '{source.Host}' is not a host (lowercase host name, optional '*.' and port, no scheme or path).");
    }
}
