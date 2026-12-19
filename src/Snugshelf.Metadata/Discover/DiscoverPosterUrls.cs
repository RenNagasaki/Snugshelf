using Microsoft.EntityFrameworkCore;
using Snugshelf.Core.Requests;
using Snugshelf.Data;
using Snugshelf.Metadata.Images;

namespace Snugshelf.Metadata.Discover;

/// <summary>Discover poster URLs for modules without the image signing (requests, D146): one token generation read per call.</summary>
public sealed class DiscoverPosterUrls(IDbContextFactory<SnugshelfDbContext> contexts, CandidatePosters posters) : IDiscoverPosterUrls
{
    public async Task<IReadOnlyDictionary<string, string>> SignAsync(Guid viewerId, IEnumerable<string?> posterPaths, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(posterPaths);
        var paths = posterPaths.OfType<string>().Distinct(StringComparer.Ordinal).ToList();
        var result = new Dictionary<string, string>(StringComparer.Ordinal);
        if (paths.Count == 0)
            return result;
        long generation;
        await using (var db = await contexts.CreateDbContextAsync(cancellationToken).ConfigureAwait(false))
            generation = await TokenGenerations.OfAsync(db, viewerId, cancellationToken).ConfigureAwait(false);
        foreach (var path in paths)
        {
            if (posters.DiscoverUrlFor(viewerId, generation, path) is { } url)
                result[path] = url;
        }
        return result;
    }
}
