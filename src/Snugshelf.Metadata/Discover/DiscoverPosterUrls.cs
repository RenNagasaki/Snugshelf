using Microsoft.EntityFrameworkCore;
using Snugshelf.Core.Requests;
using Snugshelf.Data;
using Snugshelf.Metadata.Images;

namespace Snugshelf.Metadata.Discover;

/// <summary>Discover poster URLs for modules without the image signing (requests, D146): one token generation read per call.</summary>
public sealed class DiscoverPosterUrls(IDbContextFactory<SnugshelfDbContext> contexts, CandidatePosters posters) : IDiscoverPosterUrls
{
    public async Task<IReadOnlyDictionary<PosterRef, string>> SignAsync(Guid viewerId, IEnumerable<PosterRef?> posterRefs, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(posterRefs);
        var refs = posterRefs.OfType<PosterRef>().Distinct().ToList();
        var result = new Dictionary<PosterRef, string>();
        if (refs.Count == 0)
            return result;
        long generation;
        await using (var db = await contexts.CreateDbContextAsync(cancellationToken).ConfigureAwait(false))
            generation = await TokenGenerations.OfAsync(db, viewerId, cancellationToken).ConfigureAwait(false);
        foreach (var poster in refs)
        {
            if (posters.DiscoverUrlFor(viewerId, generation, poster.Provider, poster.Stored) is { } url)
                result[poster] = url;
        }
        return result;
    }
}
