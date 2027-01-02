namespace Snugshelf.Core.Import.Registry;

/// <summary>
/// The optional capabilities an import source type offers next to its history source (decision 5 of plan
/// <c>m8-ext-import-feeds</c>), in canonical order. The values are API values of <c>listImportSourceTypes</c>.
/// </summary>
public static class ImportSourceCapabilities
{
    public const string Watchlists = "watchlists";

    public const string AccountProfiles = "accountProfiles";

    public const string SelfImport = "selfImport";

    /// <summary>Every capability in canonical order.</summary>
    public static IReadOnlyList<string> All { get; } = [Watchlists, AccountProfiles, SelfImport];

    public static bool IsCapability(string? value) => value is Watchlists or AccountProfiles or SelfImport;

    /// <summary>The capabilities of a source with the given optional parts, in canonical order.</summary>
    public static IReadOnlyList<string> Of(bool watchlists, bool accountProfiles, bool selfImport)
    {
        var capabilities = new List<string>(3);
        if (watchlists)
            capabilities.Add(Watchlists);
        if (accountProfiles)
            capabilities.Add(AccountProfiles);
        if (selfImport)
            capabilities.Add(SelfImport);
        return capabilities;
    }
}

/// <summary>
/// A registered import source type as Core sees it (decision 12): the owning addon (a built-in names its own addon id),
/// the stored <c>ImportSource.Type</c> (<see cref="ReservedImportSources.TypeOf"/> for an addon, the bare name for a built-in),
/// whether it is built in and its optional capabilities (<see cref="ImportSourceCapabilities"/>, canonical order).
/// </summary>
public sealed record ImportSourceTypeInfo(string AddonId, string Type, bool BuiltIn, IReadOnlyList<string> Capabilities)
{
    public bool Has(string capability) => Capabilities.Contains(capability, StringComparer.Ordinal);
}

/// <summary>
/// Which addons serve import sources at one moment (ADDONS.md 9.2): loaded in this start, enabled now and listing
/// <c>importSources</c> in <c>contributes</c>. Built-ins always count and are not listed here. Take one per request, run
/// or sync pass and pass it on.
/// </summary>
public sealed class ImportSourceSnapshot(IReadOnlySet<string> importSourceAddons)
{
    public static ImportSourceSnapshot None { get; } = new(new HashSet<string>(StringComparer.Ordinal));

    /// <summary>Whether the addon <paramref name="addonId"/> serves import sources now (built-ins are not asked here).</summary>
    public bool IsAddonAvailable(string addonId)
    {
        ArgumentNullException.ThrowIfNull(addonId);
        return importSourceAddons.Contains(addonId);
    }
}

/// <summary>Takes an <see cref="ImportSourceSnapshot"/> (the host: <c>IAddonAvailability</c> for <c>importSources</c>).</summary>
public interface IImportSourceSnapshots
{
    Task<ImportSourceSnapshot> TakeAsync(CancellationToken cancellationToken);
}
