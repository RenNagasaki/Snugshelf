using Snugshelf.Server.Addons.Registries;

namespace Snugshelf.Server.Localization;

/// <summary>
/// Labels of catalogue providers, their lists and groups (D169 (6)): a built-in provider from the server texts
/// (<c>catalogue_providers.&lt;id&gt;[.&lt;key&gt;]</c>, <c>catalogue_lists.&lt;id&gt;.&lt;labelKey&gt;</c>,
/// <c>catalogue_groups.&lt;id&gt;.&lt;groupKey&gt;</c>), an addon provider from its translations (the same keys in camelCase
/// namespaces: <c>catalogueProviders</c>, <c>catalogueLists</c>, <c>catalogueGroups</c>).
/// </summary>
public sealed class CatalogueLabels(IServerTexts texts, AddonRegistry addons)
{
    public string Provider(string language, string providerId, string? addonId, string? key = null) =>
        Format(language, addonId, TextKeys.CatalogueProviderLabel(providerId, key), "catalogueProviders." + providerId + (key is null ? "" : "." + key));

    public string List(string language, string providerId, string? addonId, string labelKey) =>
        Format(language, addonId, TextKeys.CatalogueListLabel(providerId, labelKey), "catalogueLists." + providerId + "." + labelKey);

    public string Group(string language, string providerId, string? addonId, string groupKey) =>
        Format(language, addonId, TextKeys.CatalogueGroupLabel(providerId, groupKey), "catalogueGroups." + providerId + "." + groupKey);

    private string Format(string language, string? addonId, string serverKey, string addonKey)
    {
        if (addonId is null)
            return texts.Format(language, serverKey);
        var addon = addons.Addons.FirstOrDefault(a => a.Id == addonId);
        return addon is null ? addonKey : addon.Texts.Format(language, addonKey);
    }
}
