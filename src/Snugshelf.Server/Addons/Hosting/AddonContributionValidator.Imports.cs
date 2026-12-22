using Snugshelf.Addons.Abstractions.Imports;

namespace Snugshelf.Server.Addons.Hosting;

/// <summary>
/// An import source of an addon as checked at load (contract 1.6.0), stored and addressed as type
/// <c>&lt;addonId&gt;:&lt;name&gt;</c>: the history source and the optional capabilities registered under its name.
/// </summary>
public sealed record AddonImportSource(
    string Name,
    Type SourceType,
    Type? WatchlistsType,
    Type? AccountProfilesType,
    Type? SelfImportType);

public static partial class AddonContributionValidator
{
    /// <summary>The translation key of an import source's label.</summary>
    public static string ImportSourceLabelKey(string name) => "importSources." + name;

    private static List<AddonImportSource> CheckImports(AddonContributions contributions, AddonTexts texts)
    {
        var sources = contributions.ImportSources;
        if (sources.FirstOrDefault(s => !ImportRules.IsValidSourceName(s.Name)) is { } invalid)
            Fail($"import source '{invalid.Name}': the name does not match {ImportRules.SourceNamePattern}.");
        Unique("import source", sources.Select(s => s.Name));

        var names = sources.Select(s => s.Name).ToHashSet(StringComparer.Ordinal);
        CheckImportCapabilities("watchlists", contributions.ImportWatchlists, names);
        CheckImportCapabilities("account profiles", contributions.ImportAccountProfiles, names);
        CheckImportCapabilities("self-import", contributions.ImportSelfImports, names);

        var result = new List<AddonImportSource>();
        foreach (var source in sources)
        {
            RequireEnglish(texts, ImportSourceLabelKey(source.Name), $"import source '{source.Name}'");
            result.Add(new AddonImportSource(
                source.Name,
                source.SourceType,
                CapabilityOf(contributions.ImportWatchlists, source.Name),
                CapabilityOf(contributions.ImportAccountProfiles, source.Name),
                CapabilityOf(contributions.ImportSelfImports, source.Name)));
        }
        return result;
    }

    private static void CheckImportCapabilities(string what, List<AddonImportCapabilityRegistration> registrations, IReadOnlySet<string> sources)
    {
        if (registrations.FirstOrDefault(r => !sources.Contains(r.Name)) is { } orphan)
            Fail($"{what} of import source '{orphan.Name}': the addon registers no import source of that name.");
        Unique($"{what} of import source", registrations.Select(r => r.Name));
    }

    private static Type? CapabilityOf(List<AddonImportCapabilityRegistration> registrations, string name) =>
        registrations.FirstOrDefault(r => r.Name == name)?.CapabilityType;
}
