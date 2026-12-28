using Snugshelf.Core.Items.Kinds;
using Snugshelf.Core.Libraries;
using Snugshelf.Core.Metadata.Providers;
using Snugshelf.Metadata.Providers;
using Snugshelf.Server.Addons.Registries;
using Snugshelf.Server.Localization;

namespace Snugshelf.Server.Libraries;

/// <summary>
/// Answer of <c>GET /library-types</c>: every library type registered at this start in registry order (types of
/// first-party addons, built-ins, then the types of the other addons by addon id).
/// </summary>
public sealed record LibraryTypeList(IReadOnlyList<LibraryTypeView> Types);

/// <summary>
/// One registered library type. <c>AddonId</c>: <c>null</c> for a built-in type. <c>Label</c>: the localized name (an
/// addon's <c>libraryTypes.&lt;name&gt;</c> translation). <c>HasFolders</c>/<c>HasItems</c>: the type reads folders and
/// holds items. <c>Listed</c>, <c>FillerCapable</c>: some kind has the flag; <c>Series</c>: some kind is a series;
/// <c>ContentKind</c>: the content kind of its top-level kinds (<c>null</c> for none or two). <c>DefaultMetadataProviders</c>:
/// the provider list a library of the type uses without its own <c>MetadataProviders</c> setting (registered providers
/// serving a kind of the type, D169 (4)).
/// </summary>
public sealed record LibraryTypeView(
    string Name,
    string? AddonId,
    string Label,
    bool HasFolders,
    bool HasItems,
    bool Listed,
    bool FillerCapable,
    bool Series,
    ContentKind? ContentKind,
    IReadOnlyList<LibraryTypeKindView> Kinds,
    IReadOnlyList<string> DefaultMetadataProviders);

/// <summary>
/// One item kind of a library type (D165). <c>Flags</c>: <c>progress</c>, <c>listed</c>, <c>fillerCapable</c>.
/// <c>Engine</c>: the native engine of a playable kind (ADDONS.md 5.3), <c>null</c> for containers and kinds without one.
/// </summary>
public sealed record LibraryTypeKindView(string Name, ItemKindRole Role, IReadOnlyList<string> Flags, ContentKind? ContentKind, string? Engine);

/// <summary>Answer of <c>GET /metadata-providers</c>: the metadata providers registered at this start in registry order.</summary>
public sealed record MetadataProviderList(IReadOnlyList<MetadataProviderView> Providers);

/// <summary>
/// One registered metadata provider (D169): <c>AddonId</c> <c>null</c> for a built-in; <c>Label</c> localized;
/// <c>Kinds</c> the item kinds it serves; <c>IdentityKeys</c> the external id keys a fix-match accepts for it;
/// <c>Search</c> whether it offers fix-match candidates; <c>Orderings</c> its episode orderings as stored values
/// (<c>&lt;id&gt;.&lt;name&gt;</c>) with labels; <c>ImageSizes</c> the sizes of its images; <c>Active</c> whether it counts right now.
/// </summary>
public sealed record MetadataProviderView(
    string Id,
    string? AddonId,
    string Label,
    IReadOnlyList<string> Kinds,
    IReadOnlyList<string> IdentityKeys,
    bool Search,
    IReadOnlyList<MetadataOrderingView> Orderings,
    IReadOnlyList<string> ImageSizes,
    bool Active);

/// <summary>An episode ordering of a provider: the stored value (<c>tmdb.aired</c>) and its localized label.</summary>
public sealed record MetadataOrderingView(string Value, string Label);

/// <summary>
/// Builds <see cref="LibraryTypeList"/> and <see cref="MetadataProviderList"/> from the frozen registries in the request
/// language.
/// </summary>
public sealed class LibraryTypeListing(
    ILibraryTypeRegistry libraryTypes, AddonRegistry addons, IServerTexts texts, IMetadataProviderRegistry metadataRegistry, IMetadataProviders metadataProviders)
{
    // A built-in type has its name under this prefix in library-types.json; a test type without one shows its name.
    private const string BuiltInLabelPrefix = "library_types.";
    private const string TextFallback = "en";

    public LibraryTypeList List(string language)
    {
        var types = new List<LibraryTypeView>();
        foreach (var handler in libraryTypes.All)
        {
            types.Add(new LibraryTypeView(
                handler.LibraryType,
                handler.AddonId,
                Label(handler, language),
                handler.HasFolders,
                handler.HasItems,
                handler.Kinds.Any(k => k.Flags.HasFlag(ItemKindFlags.Listed)),
                handler.Kinds.Any(k => k.Flags.HasFlag(ItemKindFlags.FillerCapable)),
                handler.Kinds.Any(k => k.Role == ItemKindRole.Series),
                libraryTypes.ContentKindOf(handler.LibraryType),
                [.. handler.Kinds.Select(k => new LibraryTypeKindView(k.Kind.Value, k.Role, Flags(k.Flags), k.ContentKind, k.Engine))],
                [.. metadataRegistry.EffectiveList(handler.LibraryType, null).Select(p => p.Id)]));
        }
        return new LibraryTypeList(types);
    }

    public MetadataProviderList MetadataProviderList(string language, ProviderSnapshot snapshot)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        var list = new List<MetadataProviderView>();
        foreach (var info in metadataRegistry.All)
        {
            var provider = metadataProviders.Find(info.Id);
            var orderings = provider?.Orderings ?? [];
            list.Add(new MetadataProviderView(
                info.Id,
                info.AddonId,
                ProviderText(info.AddonId, language, info.Id, null),
                info.Kinds,
                info.IdentityKeys,
                info.SupportsSearch,
                [.. info.Orderings.Select(name => new MetadataOrderingView(info.OrderingValue(name),
                    ProviderText(info.AddonId, language, info.Id, orderings.FirstOrDefault(o => o.Name == name)?.LabelKey ?? name)))],
                provider?.Images?.Sizes ?? [],
                snapshot.IsMetadataActive(info.Id)));
        }
        return new MetadataProviderList(list);
    }

    /// <summary>A provider label: the addon's <c>metadataProviders.&lt;id&gt;[.&lt;labelKey&gt;]</c> or the built-in server text.</summary>
    private string ProviderText(string? addonId, string language, string id, string? labelKey)
    {
        if (addonId is not null)
        {
            var key = "metadataProviders." + id + (labelKey is null ? "" : "." + labelKey);
            return addons.Addons.FirstOrDefault(a => a.Id == addonId) is { } addon ? addon.Texts.Format(language, key) : labelKey ?? id;
        }
        var builtIn = labelKey is null ? TextKeys.MetadataProviderLabel(id) : TextKeys.MetadataOrderingLabel(id, labelKey);
        return texts.Contains(TextFallback, builtIn) ? texts.Format(language, builtIn) : labelKey ?? id;
    }

    private string Label(ILibraryTypeHandler handler, string language)
    {
        if (handler.AddonId is { } addonId)
        {
            var addon = addons.Addons.FirstOrDefault(a => a.Id == addonId);
            return addon is null ? handler.LibraryType : addon.Texts.Format(language, "libraryTypes." + handler.LibraryType);
        }
        var key = BuiltInLabelPrefix + handler.LibraryType;
        return texts.Contains(TextFallback, key) ? texts.Format(language, key) : handler.LibraryType;
    }

    private static IReadOnlyList<string> Flags(ItemKindFlags flags)
    {
        var names = new List<string>(3);
        if (flags.HasFlag(ItemKindFlags.Progress))
            names.Add("progress");
        if (flags.HasFlag(ItemKindFlags.Listed))
            names.Add("listed");
        if (flags.HasFlag(ItemKindFlags.FillerCapable))
            names.Add("fillerCapable");
        return names;
    }
}
