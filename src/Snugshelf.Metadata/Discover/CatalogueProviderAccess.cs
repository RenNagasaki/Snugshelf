using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Http;
using Snugshelf.Addons.Abstractions.Catalogue;
using Snugshelf.Core.Catalogue;
using Snugshelf.Core.Catalogue.Providers;
using Snugshelf.Core.Entities;
using Snugshelf.Core.Metadata.Providers;
using Snugshelf.Core.Problems;
using Snugshelf.Metadata.Refresh;

namespace Snugshelf.Metadata.Discover;

/// <summary>
/// A built-in catalogue provider of this module (D169 (1)): the contract provider plus its id, registered as a singleton
/// through <see cref="CatalogueProviderServices"/> in registry order. Built-ins run without the addon guard.
/// </summary>
public interface IBuiltInCatalogueProvider : ICatalogueProvider
{
    string Id { get; }
}

/// <summary>
/// The catalogue providers of this start as contract instances (the host's adapter); an addon provider comes wrapped
/// in a fresh scope, the failure guard and its time limit per call. Order and static members:
/// <see cref="ICatalogueProviderRegistry"/>.
/// </summary>
public interface ICatalogueProviders
{
    /// <summary>The provider registered as <paramref name="id"/>, <c>null</c> when none is.</summary>
    ICatalogueProvider? Find(string id);
}

/// <summary>Why a catalogue call is refused, as a problem answer with its server text (D173).</summary>
public sealed record CatalogueRefusal(int Status, string Code, string Message, ProblemText? Text = null);

/// <summary>An active catalogue provider with its registry entry.</summary>
public sealed record ActiveCatalogueProvider(CatalogueProviderInfo Info, ICatalogueProvider Provider);

/// <summary>
/// The catalogue checks every Discover-backed operation shares (D169 (5)): a title id from a client is checked in the
/// order syntax and key rule (400 <c>discover.id_invalid</c>), no active catalogue provider at all (409
/// <c>feature.unavailable</c>), provider not registered or not active (404 <c>discover.not_found</c>). Activity comes
/// from a fresh <see cref="ProviderSnapshot"/> per operation; registry and providers are read on use.
/// </summary>
public sealed class CatalogueAccess(ICatalogueProviderRegistry registry, ICatalogueProviders providers, IProviderSnapshots snapshots)
{
    public static readonly CatalogueRefusal FeatureOff =
        new(StatusCodes.Status409Conflict, CatalogueErrors.FeatureUnavailable, "No catalogue provider is active.",
            ProblemText.Of("problems.feature.unavailable.catalogue_off"));

    public static readonly CatalogueRefusal NotFound =
        new(StatusCodes.Status404NotFound, CatalogueErrors.NotFound, "No active catalogue serves this title.",
            ProblemText.Of("problems.discover.not_found.not_served"));

    public static readonly CatalogueRefusal Invalid =
        new(StatusCodes.Status400BadRequest, CatalogueErrors.IdInvalid, "catalogueId is <provider>:<key> with a key the provider accepts.");

    public static readonly CatalogueRefusal Unavailable =
        new(StatusCodes.Status503ServiceUnavailable, MetadataRefreshJobHandler.ProviderUnavailableNotice, "The catalogue provider is not reachable.",
            ProblemText.Of("problems.metadata.provider_unavailable.discover_catalogue"));

    public ICatalogueProviderRegistry Registry => registry;

    public Task<ProviderSnapshot> SnapshotAsync(CancellationToken cancellationToken) => snapshots.TakeAsync(cancellationToken);

    /// <summary>The registry's check of a client value: malformed or a refused key is <see cref="CatalogueTitleCheck.Invalid"/>.</summary>
    public CatalogueTitleCheck Check(string? value, out CatalogueId id) =>
        CatalogueId.TryParse(value, out id) ? registry.CheckTitle(id) : CatalogueTitleCheck.Invalid;

    /// <summary>
    /// A title from a route or query: kind <c>movie</c>/<c>show</c> and a catalogue id that is not
    /// <see cref="CatalogueTitleCheck.Invalid"/>. An unregistered provider passes; the operation answers it like an unknown title.
    /// </summary>
    public bool TryParseTitle(string? kind, string? catalogueId, out DiscoverKind discoverKind, out CatalogueId id)
    {
        id = default;
        return Enum.TryParse(kind, true, out discoverKind) && Enum.IsDefined(discoverKind)
            && Check(catalogueId, out id) != CatalogueTitleCheck.Invalid;
    }

    /// <summary>The active providers in registry order (built-ins first, then addons in load order).</summary>
    public IReadOnlyList<ActiveCatalogueProvider> Active(ProviderSnapshot snapshot) =>
        [.. registry.Active(snapshot).Select(info => providers.Find(info.Id) is { } provider ? new ActiveCatalogueProvider(info, provider) : null)
            .OfType<ActiveCatalogueProvider>()];

    /// <summary><c>null</c> while some catalogue provider is active, else 409 <c>feature.unavailable</c>.</summary>
    public async Task<CatalogueRefusal?> FeatureAsync(CancellationToken cancellationToken) =>
        registry.AnyActive(await snapshots.TakeAsync(cancellationToken).ConfigureAwait(false)) ? null : FeatureOff;

    /// <summary>The active provider of <paramref name="providerId"/>, <c>null</c> when it is unregistered or inactive.</summary>
    public ICatalogueProvider? ActiveProvider(ProviderSnapshot snapshot, string providerId)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        return providerId is not null && snapshot.IsCatalogueActive(providerId) && registry.Find(providerId) is not null ? providers.Find(providerId) : null;
    }

    /// <summary>The provider that answers <paramref name="id"/>, or the refusal in the order of the class summary.</summary>
    public async Task<(ICatalogueProvider? Provider, CatalogueRefusal? Refusal)> ResolveAsync(CatalogueId id, CancellationToken cancellationToken) =>
        Resolve(await snapshots.TakeAsync(cancellationToken).ConfigureAwait(false), id);

    public (ICatalogueProvider? Provider, CatalogueRefusal? Refusal) Resolve(ProviderSnapshot snapshot, CatalogueId id)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        var check = registry.CheckTitle(id);
        if (check == CatalogueTitleCheck.Invalid)
            return (null, Invalid);
        if (!registry.AnyActive(snapshot))
            return (null, FeatureOff);
        if (check == CatalogueTitleCheck.NotServed || ActiveProvider(snapshot, id.Provider) is not { } provider)
            return (null, NotFound);
        return (provider, null);
    }
}

/// <summary>Discover kinds and contract content kinds: a show is <c>series</c>, a movie <c>movie</c>.</summary>
public static class CatalogueContent
{
    public static string Of(DiscoverKind kind) => kind == DiscoverKind.Show ? CatalogueContentKinds.Series : CatalogueContentKinds.Movie;

    public static DiscoverKind KindOf(string contentKind) => contentKind == CatalogueContentKinds.Series ? DiscoverKind.Show : DiscoverKind.Movie;

    /// <summary>
    /// Whether a list's library condition holds for a library's settings (D169 (6)): no condition always, else the setting
    /// must have the boolean the condition names; an absent or non-boolean setting counts as false.
    /// </summary>
    public static bool Passes(CatalogueLibraryFilter? filter, JsonObject? settings)
    {
        if (filter is null)
            return true;
        var value = settings?[filter.SettingKey] is JsonValue node && node.GetValueKind() == JsonValueKind.True;
        return value == filter.Value;
    }

    /// <summary>The region of a language for regional lists and certifications: <c>de-DE</c> gives <c>DE</c>, no region <c>US</c>.</summary>
    public static string RegionOf(string language)
    {
        ArgumentNullException.ThrowIfNull(language);
        return language.Length == 5 && language[2] == '-' ? language[3..].ToUpperInvariant() : "US";
    }
}
