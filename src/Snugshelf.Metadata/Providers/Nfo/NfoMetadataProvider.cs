using Snugshelf.Addons.Abstractions.Metadata;
using Snugshelf.Metadata.Providers.Tmdb;

namespace Snugshelf.Metadata.Providers.Nfo;

/// <summary>
/// The built-in metadata provider <c>nfo</c> (D169 (3)): NFO files and local artwork of the Kodi convention through
/// <see cref="LocalFiles"/> and <see cref="NfoReader"/>. No search, no orderings, no identity keys; the ids of its files
/// are safe ids and their person and collection ids are TMDB ids. Images are local paths. Always active.
/// </summary>
public sealed class NfoMetadataProvider : IBuiltInMetadataProvider
{
    public const string ProviderId = "nfo";

    private const string Movie = "movie";
    private const string Show = "show";
    private const string Season = "season";
    private const string Episode = "episode";

    public string Id => ProviderId;

    public IReadOnlyList<string> Kinds { get; } = [Movie, Show, Season, Episode];

    public bool ReadsFiles => true;

    public string? KeyOwner => TmdbIds.ProviderId;

    public Task<MetadataMatch?> MatchAsync(MetadataQuery query, CancellationToken cancellationToken) => Task.FromResult<MetadataMatch?>(null);

    /// <summary>Movie and episode from their first file (<see cref="MetadataQuery.Files"/>), a show from its folder (<see cref="MetadataQuery.Folders"/>).</summary>
    public async Task<MetadataResult?> GetAsync(MetadataQuery query, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(query);
        var record = query.Kind switch
        {
            Movie when query.Files.Count > 0 => await LocalFiles.MovieAsync(query.Files[0], cancellationToken).ConfigureAwait(false),
            Episode when query.Files.Count > 0 => await LocalFiles.EpisodeAsync(query.Files[0], cancellationToken).ConfigureAwait(false),
            Show when query.Folders.Count > 0 => await LocalFiles.ShowAsync(query.Folders[0], cancellationToken).ConfigureAwait(false),
            _ => null,
        };
        return record is null ? null : MetadataResults.ToResult(record, TmdbIds.ProviderId);
    }

    public async Task<MetadataResult?> GetSeasonFromFilesAsync(MetadataQuery query, int seasonNumber, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(query);
        if (query.Folders.Count == 0)
            return null;
        var record = await LocalFiles.SeasonAsync(query.Folders[0], query.Folders.Count > 1 ? query.Folders[1] : null, seasonNumber, cancellationToken)
            .ConfigureAwait(false);
        return MetadataResults.ToResult(record, TmdbIds.ProviderId);
    }
}
