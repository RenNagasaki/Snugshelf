using Snugshelf.Addons.Abstractions.Providers;

namespace Snugshelf.Addons.Abstractions.Metadata;

/// <summary>
/// A metadata provider (contract 1.4.0, ADDONS.md 1.1), registered with <c>IAddonBuilder.AddMetadataProvider</c> under a
/// provider id (<see cref="ProviderRules.IdPattern"/>) and listed in the manifest's <c>contributes.metadataProviders</c>;
/// NFO and TMDB come from first-party addons. A library lists its providers in order (library setting
/// <c>MetadataProviders</c>, else <c>ILibraryType.DefaultMetadataProviders</c>): the refresh asks each registered and
/// active provider that serves the item's kind, an earlier provider wins and a later one fills only empty fields.
/// <para>The host reads <see cref="Kinds"/>, <see cref="IdentityKeys"/>, <see cref="Orderings"/>, <see cref="SupportsSearch"/>,
/// <see cref="Images"/>, <see cref="ReadsFiles"/> and <see cref="KeyOwner"/> once at load; they are fixed for the start. The label is the translation
/// <c>metadataProviders.&lt;id&gt;</c> (<c>en</c> required), an ordering's label <c>metadataProviders.&lt;id&gt;.&lt;labelKey&gt;</c>.
/// Resolved from the addon's provider in a scope per call. Calls run outside core transactions with a time limit (30 s
/// per refresh call for the match, the data or a season, 10 s when the provider reads files (<see cref="ReadsFiles"/>), 5 s
/// per search and image call); <see cref="ProviderUnavailableException"/> signals an outage, any other
/// exception or the time limit counts as a failure of the provider for that item and raises <c>addon.handler_failed</c>.</para>
/// </summary>
public interface IMetadataProvider
{
    /// <summary>The item kinds this provider serves (kinds of registered library types).</summary>
    IReadOnlyList<string> Kinds { get; }

    /// <summary>Asked per call: <c>false</c> takes the provider out as if its addon were disabled (a missing API key).</summary>
    bool IsActive => true;

    /// <summary>
    /// The external id keys this provider treats as identifying (an item with one of them is matched). The provider's own
    /// id is its key in <c>ExternalId.Provider</c>; list it here when it identifies.
    /// </summary>
    IReadOnlyList<string> IdentityKeys => [];

    /// <summary>Whether <paramref name="value"/> is a valid id of <paramref name="key"/> (one of <see cref="IdentityKeys"/>) for a manual match.</summary>
    bool IsValidId(string key, string value) => ProviderRules.IsValidExternalId(value);

    /// <summary>The episode orderings this provider assigns seasons and episodes by; stored as <c>&lt;providerId&gt;.&lt;name&gt;</c>.</summary>
    IReadOnlyList<MetadataOrdering> Orderings => [];

    /// <summary>Whether <see cref="SearchAsync"/> answers (fix-match candidates, the match by title).</summary>
    bool SupportsSearch => false;

    /// <summary>The provider's images, when it serves image keys (<see cref="MetadataImage.Key"/>).</summary>
    IProviderImages? Images => null;

    /// <summary>
    /// The provider reads the library's own files (<see cref="MetadataQuery.Files"/>, <see cref="MetadataQuery.Folders"/>):
    /// it is asked for seasons (<see cref="GetSeasonFromFilesAsync"/>) and episodes too, runs in both refresh passes, and
    /// its external ids count as safe ids that replace stored ones. Default <c>false</c>.
    /// </summary>
    bool ReadsFiles => false;

    /// <summary>
    /// The provider whose person, collection, photo and image keys the results carry; <c>null</c> (default) = this provider.
    /// It must name a provider id registered at this start or one reserved for a first-party addon, else the host refuses
    /// the provider at the freeze. The NFO provider names <c>tmdb</c>, whose ids its files carry.
    /// </summary>
    string? KeyOwner => null;

    /// <summary>
    /// The provider's own key for the item of <paramref name="query"/> (by its known ids, else by title and year), <c>null</c>
    /// when it knows none. Asked only when <see cref="MetadataQuery.OwnKey"/> is unknown.
    /// </summary>
    Task<MetadataMatch?> MatchAsync(MetadataQuery query, CancellationToken cancellationToken);

    /// <summary>
    /// The provider's data for the item of <paramref name="query"/> (<see cref="MetadataQuery.OwnKey"/> set when known);
    /// <c>null</c> when it has none. A provider without keys answers from the item's files.
    /// </summary>
    Task<MetadataResult?> GetAsync(MetadataQuery query, CancellationToken cancellationToken);

    /// <summary>A season of a series with its entries numbered by <see cref="MetadataSeasonQuery.Ordering"/>; <c>null</c> when unknown.</summary>
    Task<MetadataSeason?> GetSeasonAsync(MetadataSeasonQuery query, CancellationToken cancellationToken) => Task.FromResult<MetadataSeason?>(null);

    /// <summary>
    /// A season of a series from the library's files: <see cref="MetadataQuery.Folders"/> holds the series folder and, when
    /// there is one, the season folder; <c>null</c> (default) when the provider has nothing. Asked only when
    /// <see cref="ReadsFiles"/> is true, with the time limit of file reads (10 s).
    /// </summary>
    Task<MetadataResult?> GetSeasonFromFilesAsync(MetadataQuery query, int seasonNumber, CancellationToken cancellationToken) =>
        Task.FromResult<MetadataResult?>(null);

    /// <summary>Candidates for a manual match, best first; only asked when <see cref="SupportsSearch"/> is true.</summary>
    Task<IReadOnlyList<MetadataCandidate>> SearchAsync(MetadataSearch search, CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlyList<MetadataCandidate>>([]);
}
