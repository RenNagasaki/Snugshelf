using Snugshelf.Core.Data;
using Snugshelf.Core.Entities;
using Snugshelf.Data;
using Snugshelf.Data.Housekeeping;
using Snugshelf.Data.Lifecycle;

namespace Snugshelf.Metadata.Housekeeping;

/// <summary>
/// Verwaiste Stammzeilen <c>Genre</c>/<c>Tag</c>/<c>Person</c>/<c>Collection</c> ohne Zuordnung (DATA_MODEL, D66 Punkt 2).
/// Ein <c>metadata-refresh</c> verknüpft vorhandene Stammzeilen unter <c>scan:{lib}</c>: Der Schritt holt deshalb
/// <c>scan:{lib}</c> aller Bibliotheken mit kurzer Wartezeit und löscht unter dem Lock per <c>ExecuteDeleteAsync</c>
/// (der Lock endet vor dem Commit des Hosts). Ein Refresh im Fenster bis zum Commit scheitert dann am FK und wiederholt
/// (<c>MetadataRefreshJobHandler</c>), statt still eine Zuordnung über die Kaskade zu verlieren. Belegt → setzt aus.
/// Only TMDB/NFO collections count as orphans: manual and smart ones (D155 (k)) may stay empty.
/// A person seen by Discover stays <see cref="HousekeepingPeriods.DiscoverPeople"/> after its <c>CatalogueSeenAt</c> (D149).
/// </summary>
public sealed class OrphanMetadataStep(IJobLock locks, HousekeepingOptions options) : IHousekeepingStep
{
    public string Name => "metadata-orphans";

    public int Order => 90;

    public async Task<HousekeepingStepResult> RunAsync(SnugshelfDbContext db, HousekeepingContext context, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(db);
        ArgumentNullException.ThrowIfNull(context);
        var discoverCutoff = context.Now - HousekeepingPeriods.DiscoverPeople;
        await using var held = await HousekeepingLocks.AcquireAllScansAsync(db, locks, options.LockWait, cancellationToken).ConfigureAwait(false);
        var batch = options.BatchSize;
        var itemGenres = db.ItemGenres;
        var itemTags = db.ItemTags;
        var credits = db.Credits;
        var itemCollections = db.ItemCollections;
        var genres = await HousekeepingDelete.BatchAsync(db.Genres, g => !itemGenres.Any(x => x.GenreId == g.Id), batch, cancellationToken).ConfigureAwait(false);
        var tags = await HousekeepingDelete.BatchAsync(db.Tags, t => !itemTags.Any(x => x.TagId == t.Id), batch, cancellationToken).ConfigureAwait(false);
        var people = await HousekeepingDelete.BatchAsync(db.People, p => !credits.Any(c => c.PersonId == p.Id) && (p.CatalogueSeenAt == null || p.CatalogueSeenAt < discoverCutoff), batch, cancellationToken).ConfigureAwait(false);
        var collections = await HousekeepingDelete.BatchAsync(db.Collections, c => c.Kind == CollectionKind.Provider && !itemCollections.Any(x => x.CollectionId == c.Id), batch, cancellationToken)
            .ConfigureAwait(false);
        return HousekeepingDelete.Combine(genres, tags, people, collections);
    }
}
