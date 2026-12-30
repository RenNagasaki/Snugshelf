using System.Text.RegularExpressions;
using Snugshelf.Addons.Abstractions.Catalogue;
using Snugshelf.Addons.Abstractions.Metadata;
using Snugshelf.Addons.Abstractions.Providers;
using Snugshelf.Core.Entities;
using Snugshelf.Core.Metadata.Providers;

namespace Snugshelf.Server.Addons.Hosting;

/// <summary>
/// A metadata provider of an addon as read at load (contract 1.4.0): its static members, fixed for the start.
/// <see cref="ImageSizes"/> is empty without images; <see cref="PhotoSize"/> is one of them or <c>null</c> (contract 1.9.0); <see cref="KeyOwner"/> is the effective owner (the own id when the
/// provider names none), checked against the registered ids once every addon is loaded (<see cref="AddonContributionValidator.KeyOwnerRefusals"/>).
/// </summary>
public sealed record AddonMetadataProvider(
    string Id,
    Type ProviderType,
    IReadOnlyList<string> Kinds,
    IReadOnlyList<string> IdentityKeys,
    IReadOnlyList<MetadataOrdering> Orderings,
    bool SupportsSearch,
    IReadOnlyList<string> ImageSizes,
    string? PhotoSize,
    bool ReadsFiles,
    string KeyOwner);

/// <summary>An addon metadata provider left out of the registry because its key owner names no registered provider.</summary>
public sealed record AddonKeyOwnerRefusal(string AddonId, string ProviderId, string KeyOwner)
{
    public string Reason => $"metadata provider '{ProviderId}' is not registered: its key owner '{KeyOwner}' is no provider registered at this start.";
}

/// <summary>A catalogue provider of an addon as read at load (contract 1.4.0): its lists, attribution and image sizes.</summary>
public sealed record AddonCatalogueProvider(
    string Id,
    Type ProviderType,
    IReadOnlyList<CatalogueList> Lists,
    string? AttributionLabelKey,
    IReadOnlyList<string> ImageSizes,
    string? PhotoSize);

public static partial class AddonContributionValidator
{
    /// <summary>The translation key of a metadata provider's label.</summary>
    public static string MetadataProviderLabelKey(string id) => "metadataProviders." + id;

    /// <summary>The translation key of an episode ordering's label.</summary>
    public static string OrderingLabelKey(string id, string labelKey) => "metadataProviders." + id + "." + labelKey;

    /// <summary>The translation key of a catalogue provider's label (and with a key its attribution).</summary>
    public static string CatalogueProviderLabelKey(string id, string? key = null) => "catalogueProviders." + id + (key is null ? "" : "." + key);

    public static string CatalogueListLabelKey(string id, string labelKey) => "catalogueLists." + id + "." + labelKey;

    public static string CatalogueGroupLabelKey(string id, string groupKey) => "catalogueGroups." + id + "." + groupKey;

    /// <summary>A library setting key a catalogue list filters on: 1 to 64 ASCII letters and digits, starting with a letter.</summary>
    public const string SettingKeyPattern = "^[A-Za-z][A-Za-z0-9]{0,63}$";

    [GeneratedRegex(SettingKeyPattern, RegexOptions.CultureInvariant)]
    private static partial Regex SettingKeyRegex();

    private static (List<AddonMetadataProvider> Metadata, List<AddonCatalogueProvider> Catalogue) CheckProviders(
        string addonId, AddonContributions contributions, IServiceProvider services, AddonTexts texts, AddonTakenNames taken)
    {
        var builtIns = taken.BuiltIns;
        var earlierMetadata = taken.Earlier.SelectMany(a => a.Named.MetadataProviders.Select(p => (Owner: "addon " + a.Id, Provider: p))).ToList();
        var earlierCatalogue = taken.Earlier.SelectMany(a => a.Named.CatalogueProviders.Select(p => (Owner: "addon " + a.Id, p.Id))).ToList();
        var earlierIdentityKeys = builtIns.IdentityKeys.Concat(earlierMetadata.SelectMany(e => e.Provider.IdentityKeys))
            .Concat(ReservedProviders.All.Where(p => p.AddonId != addonId).SelectMany(p => p.IdentityKeys)).ToHashSet(StringComparer.Ordinal);

        string? TakenBy(string id)
        {
            if (builtIns.MetadataProviderIds.Contains(id) || builtIns.CatalogueProviderIds.Contains(id))
                return "a built-in provider";
            if (earlierMetadata.FirstOrDefault(e => e.Provider.Id == id) is { Owner: { } metadataOwner })
                return metadataOwner;
            return earlierCatalogue.FirstOrDefault(e => e.Id == id) is { Owner: { } catalogueOwner } ? catalogueOwner : null;
        }

        CheckProviderIds("metadata provider", contributions.MetadataProviders.Select(p => p.Id), addonId, TakenBy);
        CheckProviderIds("catalogue provider", contributions.CatalogueProviders.Select(p => p.Id), addonId, TakenBy);

        var metadata = new List<AddonMetadataProvider>();
        foreach (var registration in contributions.MetadataProviders)
        {
            var provider = ReadMetadataProvider(registration, services);
            var id = provider.Id;
            if (provider.Kinds.Count == 0)
                Fail($"metadata provider '{id}' serves no kind.");
            if (provider.Kinds.Any(k => !ItemKind.IsValidName(k)))
                Fail($"metadata provider '{id}' serves the kind '{provider.Kinds.First(k => !ItemKind.IsValidName(k))}', which is no valid kind name (lowercase letters, digits and hyphens, at most {ItemKind.MaxLength}).");
            Unique($"kind of metadata provider '{id}'", provider.Kinds);
            if (provider.IdentityKeys.FirstOrDefault(k => !ProviderRules.IsValidId(k)) is { } badKey)
                Fail($"metadata provider '{id}': the identity key '{badKey}' does not match {ProviderRules.IdPattern}.");
            Unique($"identity key of metadata provider '{id}'", provider.IdentityKeys);
            if (earlierIdentityKeys.Contains(id) && !provider.IdentityKeys.Contains(id, StringComparer.Ordinal))
                Fail($"metadata provider '{id}': the id is an identity key of an earlier provider; declare it as an own identity key to take it.");
            foreach (var ordering in provider.Orderings)
            {
                if (!ProviderRules.IsValidName(ordering.Name))
                    Fail($"metadata provider '{id}': the ordering '{ordering.Name}' does not match {ProviderRules.NamePattern}.");
                if (!ProviderRules.IsValidKey(ordering.LabelKey))
                    Fail($"metadata provider '{id}': the label key '{ordering.LabelKey}' of ordering '{ordering.Name}' does not match {ProviderRules.KeyPattern}.");
                RequireEnglish(texts, OrderingLabelKey(id, ordering.LabelKey), $"ordering '{ordering.Name}' of metadata provider '{id}'");
            }
            Unique($"ordering of metadata provider '{id}'", provider.Orderings.Select(o => o.Name));
            RequireEnglish(texts, MetadataProviderLabelKey(id), $"metadata provider '{id}'");
            metadata.Add(provider);
        }

        var catalogue = new List<AddonCatalogueProvider>();
        foreach (var registration in contributions.CatalogueProviders)
        {
            var provider = ReadCatalogueProvider(registration, services);
            var id = provider.Id;
            if (earlierIdentityKeys.Contains(id) && !metadata.Any(m => m.Id == id && m.IdentityKeys.Contains(id, StringComparer.Ordinal)))
                Fail($"catalogue provider '{id}': the id is an identity key of an earlier provider; only the addon's metadata provider of the same id that declares it may take it.");
            foreach (var list in provider.Lists)
                CheckList(id, list, texts);
            Unique($"list of catalogue provider '{id}'", provider.Lists.Select(l => l.Key));
            if (provider.AttributionLabelKey is { } attribution)
            {
                if (!ProviderRules.IsValidKey(attribution))
                    Fail($"catalogue provider '{id}': the attribution key '{attribution}' does not match {ProviderRules.KeyPattern}.");
                RequireEnglish(texts, CatalogueProviderLabelKey(id, attribution), $"attribution of catalogue provider '{id}'");
            }
            RequireEnglish(texts, CatalogueProviderLabelKey(id), $"catalogue provider '{id}'");
            catalogue.Add(provider);
        }
        return (metadata, catalogue);
    }

    /// <summary>
    /// The addon metadata providers whose key owner names no provider id registered at this start (a built-in id of either
    /// point, or a metadata or catalogue provider of a loaded addon) and no reserved one (<see cref="ReservedProviders"/>,
    /// whose addon may be off), in addon id and registration order. A refused
    /// provider's id no longer counts, so a provider naming it is refused too.
    /// </summary>
    public static IReadOnlyList<AddonKeyOwnerRefusal> KeyOwnerRefusals(IReadOnlySet<string> builtInIds, IReadOnlyList<LoadedAddon> addons)
    {
        ArgumentNullException.ThrowIfNull(builtInIds);
        ArgumentNullException.ThrowIfNull(addons);
        var metadata = addons.SelectMany(a => a.Named.MetadataProviders.Select(p => (Addon: a.Id, Provider: p))).ToList();
        var catalogueIds = addons.SelectMany(a => a.Named.CatalogueProviders.Select(p => p.Id)).ToHashSet(StringComparer.Ordinal);
        var refused = new HashSet<(string Addon, string Provider)>();
        while (true)
        {
            var kept = metadata.Where(m => !refused.Contains((m.Addon, m.Provider.Id))).ToList();
            var registered = builtInIds.Concat(ReservedProviders.All.Select(p => p.Id)).Concat(catalogueIds).Concat(kept.Select(m => m.Provider.Id)).ToHashSet(StringComparer.Ordinal);
            var next = kept.Where(m => !registered.Contains(m.Provider.KeyOwner)).ToList();
            if (next.Count == 0)
                break;
            refused.UnionWith(next.Select(m => (m.Addon, m.Provider.Id)));
        }

        return [.. metadata.Where(m => refused.Contains((m.Addon, m.Provider.Id)))
            .Select(m => new AddonKeyOwnerRefusal(m.Addon, m.Provider.Id, m.Provider.KeyOwner))];
    }

    private static void CheckProviderIds(string what, IEnumerable<string> ids, string addonId, Func<string, string?> takenBy)
    {
        var list = ids.ToList();
        foreach (var id in list)
        {
            if (!ProviderRules.IsValidId(id))
                Fail($"{what} '{id}': the id does not match {ProviderRules.IdPattern}.");
            if (id == ProviderRules.ReservedId)
                Fail($"{what} '{id}': the id is reserved for the file numbering.");
            if (takenBy(id) is { } owner)
                Fail($"{what} '{id}' is already registered by {owner}.");
            if (ReservedProviders.Find(id) is { } reserved && reserved.AddonId != addonId)
                Fail($"{what} '{id}': the id is reserved for {reserved.AddonId}.");
        }
        Unique(what, list);
    }

    private static void CheckList(string id, CatalogueList list, AddonTexts texts)
    {
        if (list is null)
            Fail($"catalogue provider '{id}' lists a null list.");
        var what = $"list '{list.Key}' of catalogue provider '{id}'";
        if (!ProviderRules.IsValidKey(list.Key))
            Fail($"{what}: the key does not match {ProviderRules.KeyPattern}.");
        if (!ProviderRules.IsValidKey(list.LabelKey))
            Fail($"{what}: the label key '{list.LabelKey}' does not match {ProviderRules.KeyPattern}.");
        if (!CatalogueContentKinds.IsKnown(list.ContentKind))
            Fail($"{what}: the content kind '{list.ContentKind}' is neither '{CatalogueContentKinds.Movie}' nor '{CatalogueContentKinds.Series}'.");
        if (list.Places is null || list.Places.Count == 0)
            Fail($"{what} names no place.");
        if (list.Places.FirstOrDefault(p => !CataloguePlaces.IsKnown(p)) is { } place)
            Fail($"{what}: the place '{place}' is neither '{CataloguePlaces.Discover}' nor '{CataloguePlaces.Library}'.");
        Unique($"place of {what}", list.Places);
        if (list.GroupKey is { } group)
        {
            if (!ProviderRules.IsValidKey(group))
                Fail($"{what}: the group key '{group}' does not match {ProviderRules.KeyPattern}.");
            RequireEnglish(texts, CatalogueGroupLabelKey(id, group), $"group '{group}' of catalogue provider '{id}'");
        }
        if (list.LibraryFilter is { } filter && (filter.SettingKey is null || !SettingKeyRegex().IsMatch(filter.SettingKey)))
            Fail($"{what}: the library filter key '{filter.SettingKey}' does not match {SettingKeyPattern}.");
        RequireEnglish(texts, CatalogueListLabelKey(id, list.LabelKey), what);
    }

    private static AddonMetadataProvider ReadMetadataProvider(AddonMetadataProviderRegistration registration, IServiceProvider services) =>
        ReadProvider("metadata provider", registration.Id, registration.ProviderType, services, (IMetadataProvider provider) =>
        {
            var (sizes, photoSize) = ReadImages(provider.Images);
            return new AddonMetadataProvider(
                registration.Id,
                registration.ProviderType,
                [.. provider.Kinds ?? throw new InvalidOperationException("its kinds are null.")],
                [.. provider.IdentityKeys ?? throw new InvalidOperationException("its identity keys are null.")],
                [.. (provider.Orderings ?? throw new InvalidOperationException("its orderings are null."))
                    .Select(o => o ?? throw new InvalidOperationException("it lists a null ordering."))],
                provider.SupportsSearch,
                sizes,
                photoSize,
                provider.ReadsFiles,
                provider.KeyOwner ?? registration.Id);
        });

    private static AddonCatalogueProvider ReadCatalogueProvider(AddonCatalogueProviderRegistration registration, IServiceProvider services) =>
        ReadProvider("catalogue provider", registration.Id, registration.ProviderType, services, (ICatalogueProvider provider) =>
        {
            var (sizes, photoSize) = ReadImages(provider.Images);
            return new AddonCatalogueProvider(
                registration.Id,
                registration.ProviderType,
                [.. provider.Lists ?? throw new InvalidOperationException("its lists are null.")],
                provider.AttributionLabelKey,
                sizes,
                photoSize);
        });

    private static (IReadOnlyList<string> Sizes, string? PhotoSize) ReadImages(IProviderImages? images)
    {
        if (images is null)
            return ([], null);
        List<string> sizes = [.. images.Sizes ?? throw new InvalidOperationException("its image sizes are null.")];
        if (sizes.Count == 0)
            throw new InvalidOperationException("its images name no size.");
        if (sizes.FirstOrDefault(s => !ProviderRules.IsValidName(s)) is { } bad)
            throw new InvalidOperationException($"the image size '{bad}' does not match {ProviderRules.NamePattern}.");
        if (sizes.Distinct(StringComparer.Ordinal).Count() != sizes.Count)
            throw new InvalidOperationException("an image size is listed twice.");
        var photoSize = images.PhotoSize;
        if (photoSize is not null && !sizes.Contains(photoSize, StringComparer.Ordinal))
            throw new InvalidOperationException($"the photo size '{photoSize}' is none of its image sizes.");
        return (sizes, photoSize);
    }

    private static TResult ReadProvider<TProvider, TResult>(string what, string id, Type type, IServiceProvider services, Func<TProvider, TResult> read)
        where TProvider : class
    {
        try
        {
            using var scope = services.CreateScope();
            return read((TProvider)scope.ServiceProvider.GetRequiredService(type));
        }
        catch (AddonContributionException)
        {
            throw;
        }
#pragma warning disable CA1031 // A provider that throws while it is read refuses the addon with the reason.
        catch (Exception e)
#pragma warning restore CA1031
        {
            throw new AddonContributionException($"{what} '{id}': {e.Message}");
        }
    }

    private static void RequireEnglish(AddonTexts texts, string key, string what)
    {
        if (!texts.Contains(AddonTexts.Fallback, key))
            Fail($"{what} has no English label ('{key}' in {AddonTexts.FolderName}/{AddonTexts.Fallback}.json).");
    }
}
