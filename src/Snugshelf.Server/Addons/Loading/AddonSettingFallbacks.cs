using Snugshelf.Core.Metadata.Providers;

namespace Snugshelf.Server.Addons.Loading;

/// <summary>
/// Settings the server read itself before a first-party addon took them over: the old key fills the addon's setting while
/// that one is unset or blank, so an operator changes nothing. The configuration comes from <c>FileSecretResolver</c>, which
/// has resolved <c>_FILE</c> for both names.
/// </summary>
internal static class AddonSettingFallbacks
{
    private static readonly IReadOnlyList<(string AddonId, string Setting, string OldKey)> Fallbacks =
        [(ReservedProviders.TmdbAddonId, "api-key", "Metadata:TmdbApiKey")];

    /// <summary>The configuration section <c>Addons:&lt;addonId&gt;</c> with the old values filled in.</summary>
    public static IConfiguration Section(IConfiguration resolved, string addonId)
    {
        ArgumentNullException.ThrowIfNull(resolved);
        IConfiguration section = resolved.GetSection("Addons:" + addonId);
        var values = Fallbacks
            .Where(f => f.AddonId == addonId && string.IsNullOrWhiteSpace(section[f.Setting]) && !string.IsNullOrWhiteSpace(resolved[f.OldKey]))
            .ToDictionary(f => f.Setting, f => resolved[f.OldKey], StringComparer.OrdinalIgnoreCase);
        return values.Count == 0
            ? section
            : new ConfigurationBuilder().AddConfiguration(section).AddInMemoryCollection(values).Build();
    }
}
