namespace Snugshelf.Server.Localization;

/// <summary>
/// Labels of the built-in catalogue providers, their lists and list groups and the attribution (D169; production has none):
/// <c>catalogue_providers.&lt;id&gt;[.&lt;key&gt;]</c>, <c>catalogue_lists.&lt;id&gt;.&lt;labelKey&gt;</c>,
/// <c>catalogue_groups.&lt;id&gt;.&lt;groupKey&gt;</c>.
/// </summary>
public static partial class TextKeys
{
    public static string CatalogueProviderLabel(string id, string? key = null) => "catalogue_providers." + id + (key is null ? "" : "." + key);

    public static string CatalogueListLabel(string id, string labelKey) => "catalogue_lists." + id + "." + labelKey;

    public static string CatalogueGroupLabel(string id, string groupKey) => "catalogue_groups." + id + "." + groupKey;
}
