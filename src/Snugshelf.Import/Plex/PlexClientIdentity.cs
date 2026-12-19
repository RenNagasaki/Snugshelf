using Microsoft.EntityFrameworkCore;
using Snugshelf.Core.Entities;
using Snugshelf.Data;

namespace Snugshelf.Import.Plex;

/// <summary>
/// <c>ServerSettings.PlexClientIdentifier</c> (D155 (h)): generated on first use, written only while the column is still
/// empty and then re-read, so two parallel first calls end with the same value. Kept in memory once known.
/// </summary>
public sealed class PlexClientIdentity(IDbContextFactory<SnugshelfDbContext> contexts)
{
    private string? _known;

    public async Task<string> GetAsync(CancellationToken cancellationToken)
    {
        if (_known is { } known)
            return known;
        await using var db = await contexts.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        var stored = await ReadAsync(db, cancellationToken).ConfigureAwait(false);
        if (stored is null)
        {
            var candidate = "snugshelf-" + Guid.NewGuid().ToString("N");
            await db.ServerSettings.Where(s => s.Id == ServerSettings.SingletonId && s.PlexClientIdentifier == null)
                .ExecuteUpdateAsync(u => u.SetProperty(s => s.PlexClientIdentifier, candidate), cancellationToken).ConfigureAwait(false);
            stored = await ReadAsync(db, cancellationToken).ConfigureAwait(false)
                ?? throw new InvalidOperationException("The server settings row is missing.");
        }
        _known = stored;
        return stored;
    }

    private static Task<string?> ReadAsync(SnugshelfDbContext db, CancellationToken cancellationToken) =>
        db.ServerSettings.AsNoTracking().Where(s => s.Id == ServerSettings.SingletonId).Select(s => s.PlexClientIdentifier).FirstOrDefaultAsync(cancellationToken);
}
