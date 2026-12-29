using Microsoft.EntityFrameworkCore;
using Snugshelf.Data;
using Snugshelf.Data.Housekeeping;
using Snugshelf.Data.YouTube;
using Snugshelf.Server.Api.YouTube;

namespace Snugshelf.Server.Addons.FirstPartyData;

/// <summary>
/// The check after an unlink and after the OAuth callback on <see cref="YouTubeOldRows"/>, one transaction per batch.
/// Resolved per call: mapping the endpoints must not need a database, the OpenAPI document is built without one.
/// </summary>
public sealed class YouTubeOldRowsCheck(IServiceProvider services) : IYouTubeOldRowsCheck
{
    public Task CheckUserAsync(Guid userId, CancellationToken cancellationToken) =>
        services.GetRequiredService<YouTubeOldRows>().ClearForUserAsync(userId, cancellationToken);

    public async Task CheckAllAsync(CancellationToken cancellationToken)
    {
        var oldRows = services.GetRequiredService<YouTubeOldRows>();
        var contexts = services.GetRequiredService<IDbContextFactory<SnugshelfDbContext>>();
        var batchSize = services.GetRequiredService<HousekeepingOptions>().BatchSize;
        bool more;
        do
        {
            await using var db = await contexts.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
            await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
            more = (await oldRows.ClearAllAsync(db, batchSize, cancellationToken).ConfigureAwait(false)).More;
            await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
        }
        while (more);
    }
}
