namespace Snugshelf.Server.Localization;

/// <summary>
/// Labels of the built-in metadata providers and their episode orderings (<c>metadata-providers.json</c>, D169):
/// <c>metadata_providers.&lt;id&gt;</c> and <c>metadata_providers.&lt;id&gt;.&lt;labelKey&gt;</c>.
/// </summary>
public static partial class TextKeys
{
    public const string MetadataProvidersNfo = "metadata_providers.nfo";
    public const string MetadataProvidersTmdb = "metadata_providers.tmdb";
    public const string MetadataProvidersTmdbAired = "metadata_providers.tmdb.aired";

    public static string MetadataProviderLabel(string id) => "metadata_providers." + id;

    public static string MetadataOrderingLabel(string id, string labelKey) => "metadata_providers." + id + "." + labelKey;
}
