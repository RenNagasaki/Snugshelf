using Snugshelf.Core.Items;

namespace Snugshelf.Metadata.Home;

/// <summary>
/// Candidates of the random home carousel (D152, D154) per library in memory: what <see cref="FeaturedHub.CandidatesAsync"/>
/// reads from the database, filtered per viewer with <see cref="ItemViewer.CanSee"/>. Every write path that can change the
/// candidate set or a rating publishes an item event or <c>LibraryAvailabilityChanged</c>, the cache drops the library then.
/// </summary>
public interface IFeaturedCandidateCache
{
    /// <summary>Visible movies and series with a visible episode of <paramref name="libraries"/>, in no particular order.</summary>
    ValueTask<List<Guid>> CandidatesAsync(ItemViewer viewer, IReadOnlyCollection<Guid> libraries, CancellationToken cancellationToken);

    /// <summary>Drops the entry of the library; a load that is running is still returned to its callers but not stored.</summary>
    void Invalidate(Guid libraryId);
}

/// <summary>Reads the candidates of one library for <see cref="IFeaturedCandidateCache"/>, in the system view (every rating).</summary>
public interface IFeaturedCandidateLoader
{
    Task<LibraryCandidates> LoadAsync(Guid libraryId, CancellationToken cancellationToken);
}

/// <summary>A movie with its effective age rating.</summary>
public readonly record struct CandidateMovie(Guid Id, int? AgeRating);

/// <summary>Effective ratings of a season that is not removed and of one of its episodes that is not removed.</summary>
public readonly record struct EpisodeRatings(int? Season, int? Episode);

/// <summary>A series with its rating and the distinct rating pairs of its present episodes (empty = never a candidate).</summary>
public sealed record CandidateShow(Guid Id, int? AgeRating, IReadOnlyList<EpisodeRatings> Episodes);

/// <summary>The candidates of one library for every viewer; <see cref="AddVisible"/> applies the viewer's rules.</summary>
public sealed record LibraryCandidates(Guid LibraryId, IReadOnlyList<CandidateMovie> Movies, IReadOnlyList<CandidateShow> Shows)
{
    /// <summary>A series counts when the viewer may see it and at least one of its (season, episode) pairs.</summary>
    public void AddVisible(ItemViewer viewer, List<Guid> result)
    {
        ArgumentNullException.ThrowIfNull(viewer);
        ArgumentNullException.ThrowIfNull(result);
        foreach (var movie in Movies)
        {
            if (viewer.CanSee(LibraryId, movie.AgeRating))
                result.Add(movie.Id);
        }
        foreach (var show in Shows)
        {
            if (!viewer.CanSee(LibraryId, show.AgeRating))
                continue;
            foreach (var pair in show.Episodes)
            {
                if (viewer.CanSee(LibraryId, pair.Season) && viewer.CanSee(LibraryId, pair.Episode))
                {
                    result.Add(show.Id);
                    break;
                }
            }
        }
    }
}
