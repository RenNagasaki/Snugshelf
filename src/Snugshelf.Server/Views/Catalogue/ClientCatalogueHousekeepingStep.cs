using Microsoft.EntityFrameworkCore;
using Snugshelf.Data;
using Snugshelf.Data.Housekeeping;
using Snugshelf.Data.Lifecycle;

namespace Snugshelf.Server.Views.Catalogue;

/// <summary>
/// Step <c>client-catalogues</c> (VIEWS.md 6.2): deletes catalogues unused for <see cref="Retention"/> and evicts their
/// hashes from the store's cache after the commit, so a later request with such a hash answers 409 <c>catalogue.unknown</c>.
/// </summary>
public sealed class ClientCatalogueHousekeepingStep(ClientCatalogueStore store, HousekeepingOptions options) : IHousekeepingStep
{
    public static readonly TimeSpan Retention = TimeSpan.FromDays(180);

    public string Name => "client-catalogues";

    public int Order => 84;

    public async Task<HousekeepingStepResult> RunAsync(SnugshelfDbContext db, HousekeepingContext context, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(db);
        ArgumentNullException.ThrowIfNull(context);
        var cutoff = context.Now - Retention;
        var batch = await db.ClientCatalogues.AsNoTracking().Where(c => c.LastUsedAt < cutoff).OrderBy(c => c.Id).Take(options.BatchSize)
            .Select(c => new { c.Id, c.Hash }).ToListAsync(cancellationToken).ConfigureAwait(false);
        if (batch.Count == 0)
            return new HousekeepingStepResult(0);
        var ids = batch.Select(c => c.Id).ToList();
        var deleted = await db.ClientCatalogues.Where(c => ids.Contains(c.Id) && c.LastUsedAt < cutoff)
            .ExecuteDeleteAsync(cancellationToken).ConfigureAwait(false);
        var hashes = batch.Select(c => c.Hash).ToList();
        return new HousekeepingStepResult(deleted, More: batch.Count >= options.BatchSize, AfterCommit: new AfterCommit(() => store.Evict(hashes)));
    }
}
