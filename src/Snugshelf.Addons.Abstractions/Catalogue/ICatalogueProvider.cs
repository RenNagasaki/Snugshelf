using Snugshelf.Addons.Abstractions.Providers;

namespace Snugshelf.Addons.Abstractions.Catalogue;

/// <summary>
/// A catalogue provider (contract 1.4.0, ADDONS.md 1.1): titles outside the libraries for Discover, the library's
/// Stoebern tab, wishes, requests and recommendations. Registered with <c>IAddonBuilder.AddCatalogueProvider</c> under a
/// provider id (<see cref="ProviderRules.IdPattern"/>), listed in the manifest's <c>contributes.catalogueProviders</c>; the
/// built-in TMDB catalogue implements it too. A title's catalogue id is <c>&lt;providerId&gt;:&lt;key&gt;</c>; the same
/// provider id in <c>ExternalId.Provider</c> joins a title to its items.
/// <para>The host reads <see cref="Lists"/>, <see cref="AttributionLabelKey"/> and <see cref="Images"/> once at load. The
/// provider's label is the translation <c>catalogueProviders.&lt;id&gt;</c>, a list's
/// <c>catalogueLists.&lt;id&gt;.&lt;labelKey&gt;</c>, a group's <c>catalogueGroups.&lt;id&gt;.&lt;groupKey&gt;</c> (each in
/// <c>en</c>). Calls run outside core transactions in a scope per call with a time limit (15 s per list page, 10 s for
/// aired episodes, 5 s otherwise); <see cref="ProviderUnavailableException"/> signals an outage.</para>
/// </summary>
public interface ICatalogueProvider
{
    /// <summary>Asked per call: <c>false</c> takes the provider out as if its addon were disabled.</summary>
    bool IsActive => true;

    /// <summary>The lists this provider serves, in display order.</summary>
    IReadOnlyList<CatalogueList> Lists { get; }

    /// <summary>The label key of an attribution text the About view shows while the provider is registered, active or not (<c>catalogueProviders.&lt;id&gt;.&lt;key&gt;</c>).</summary>
    string? AttributionLabelKey => null;

    /// <summary>The provider's images (posters, photos, gallery) by key.</summary>
    IProviderImages? Images => null;

    /// <summary>Whether <paramref name="key"/> can be a title or person key of this provider (malformed keys answer 400).</summary>
    bool IsValidKey(string key) => ProviderRules.IsValidExternalId(key);

    /// <summary>A page (from 1) of the list <see cref="CatalogueListQuery.ListKey"/>; <c>null</c> for an unknown list.</summary>
    Task<CataloguePage?> ListAsync(CatalogueListQuery query, CancellationToken cancellationToken);

    /// <summary>A title with its alternate ids and seasons; <c>null</c> when unknown.</summary>
    Task<CatalogueTitleInfo?> GetTitleAsync(CatalogueTitleQuery query, CancellationToken cancellationToken);

    /// <summary>The detail page of a title with trailers and gallery; <c>null</c> when unknown.</summary>
    Task<CatalogueTitleDetails?> GetTitleDetailsAsync(CatalogueDetailsQuery query, CancellationToken cancellationToken);

    /// <summary>A person's bio; <c>null</c> when unknown.</summary>
    Task<CataloguePerson?> GetPersonAsync(string personKey, string language, CancellationToken cancellationToken);

    /// <summary>The titles of a person; <c>null</c> when the person is unknown.</summary>
    Task<IReadOnlyList<CatalogueTitle>?> GetPersonTitlesAsync(string personKey, string language, CancellationToken cancellationToken);

    /// <summary>Keys of titles similar to a title, best first; <c>null</c> when the title is unknown.</summary>
    Task<IReadOnlyList<string>?> GetSimilarAsync(CatalogueTitleQuery query, CancellationToken cancellationToken);

    /// <summary>Entries of a series that aired from <see cref="CatalogueAiredQuery.From"/> to <see cref="CatalogueAiredQuery.To"/>; <c>null</c> when unknown.</summary>
    Task<IReadOnlyList<CatalogueAiredEpisode>?> GetAiredEpisodesAsync(CatalogueAiredQuery query, CancellationToken cancellationToken);

    /// <summary>The title of exactly this name and year, <c>null</c> when there is none.</summary>
    Task<CatalogueTitle?> SearchExactAsync(CatalogueExactSearch search, CancellationToken cancellationToken);
}
