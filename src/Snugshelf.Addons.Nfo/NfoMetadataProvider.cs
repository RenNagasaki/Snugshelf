using Snugshelf.Addons.Abstractions.Metadata;

namespace Snugshelf.Addons.Nfo;

/// <summary>
/// The metadata provider <c>nfo</c> (D169 (3)): NFO files and local artwork of the Kodi convention. No search, no
/// orderings, no identity keys; the person and collection ids of its files are TMDB ids. Always active.
/// </summary>
internal sealed class NfoMetadataProvider : IMetadataProvider
{
    public const string ProviderId = "nfo";

    private const string Movie = "movie";
    private const string Show = "show";
    private const string Season = "season";
    private const string Episode = "episode";

    public IReadOnlyList<string> Kinds { get; } = [Movie, Show, Season, Episode];

    public bool ReadsFiles => true;

    public string? KeyOwner => "tmdb";

    public Task<MetadataMatch?> MatchAsync(MetadataQuery query, CancellationToken cancellationToken) => Task.FromResult<MetadataMatch?>(null);

    /// <summary>Movie and episode from their first file (<see cref="MetadataQuery.Files"/>), a show from its folder (<see cref="MetadataQuery.Folders"/>).</summary>
    public async Task<MetadataResult?> GetAsync(MetadataQuery query, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(query);
        return query.Kind switch
        {
            Movie when query.Files.Count > 0 => await LocalFiles.MovieAsync(query.Files[0], cancellationToken).ConfigureAwait(false),
            Episode when query.Files.Count > 0 => await LocalFiles.EpisodeAsync(query.Files[0], cancellationToken).ConfigureAwait(false),
            Show when query.Folders.Count > 0 => await LocalFiles.ShowAsync(query.Folders[0], cancellationToken).ConfigureAwait(false),
            _ => null,
        };
    }

    public async Task<MetadataResult?> GetSeasonFromFilesAsync(MetadataQuery query, int seasonNumber, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(query);
        if (query.Folders.Count == 0)
            return null;
        return await LocalFiles.SeasonAsync(query.Folders[0], query.Folders.Count > 1 ? query.Folders[1] : null, seasonNumber, cancellationToken)
            .ConfigureAwait(false);
    }
}
