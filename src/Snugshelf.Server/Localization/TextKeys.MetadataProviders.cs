namespace Snugshelf.Server.Localization;

/// <summary>
/// Labels of the built-in metadata providers and their episode orderings (D169; production has none):
/// <c>metadata_providers.&lt;id&gt;</c> and <c>metadata_providers.&lt;id&gt;.&lt;labelKey&gt;</c>.
/// </summary>
public static partial class TextKeys
{
    public static string MetadataProviderLabel(string id) => "metadata_providers." + id;

    public static string MetadataOrderingLabel(string id, string labelKey) => "metadata_providers." + id + "." + labelKey;
}
