using Snugshelf.Core.Items;
using Snugshelf.Data;
using Snugshelf.Data.Home;
using Snugshelf.Metadata.Surprise;

namespace Snugshelf.Metadata.Home;

/// <summary>
/// Hub "Ungesehen" of the library Start tab (D155): only with <see cref="HomeContext.LibraryId"/>; the visible unwatched
/// movies and shows of that library (the candidates of "Ueberrasch mich" with only unwatched, so a show counts while one
/// visible episode is unwatched), at most <see cref="HomeContext.Limit"/> in the seeded order of <see cref="RandomPick"/>.
/// </summary>
public sealed class UnwatchedHub(SurpriseService surprise) : IHomeHub
{
    public const string Key = "unwatched";

    public int Order => 35;

    public async Task<IReadOnlyList<HomeHubResult>> GetAsync(SnugshelfDbContext db, ItemViewer viewer, HomeContext context, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(viewer);
        ArgumentNullException.ThrowIfNull(context);
        if (context.LibraryId is not { } libraryId)
            return [];
        var candidates = await surprise.CandidatesAsync(viewer, new SurpriseFilter(LibraryId: libraryId, Unwatched: true), cancellationToken)
            .ConfigureAwait(false);
        var picked = RandomPick.Take(candidates, context.Limit, context.Seed);
        return picked.Count == 0 ? [] : [new HomeHubResult(Key, libraryId, picked)];
    }
}
