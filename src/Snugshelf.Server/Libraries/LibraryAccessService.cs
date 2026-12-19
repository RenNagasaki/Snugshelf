using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Snugshelf.Core.Entities;
using Snugshelf.Core.Items;
using Snugshelf.Core.Security;
using Snugshelf.Data;
using Snugshelf.Data.Security;

namespace Snugshelf.Server.Libraries;

public sealed record LibraryAccessView(IReadOnlyList<Guid> LibraryIds);

/// <summary>
/// Zugriff pro User (D10, M1): welche Bibliotheken ein User sieht. Admins sehen alle, unabhängig von den Zeilen. Jede
/// Änderung steht als <see cref="SecurityAuditKind.LibraryAccessChanged"/> im Sicherheits-Audit (D51, D66) und setzt
/// <c>User.AccessChangedAt</c> in derselben Transaktion (D157 (4)).
/// </summary>
public sealed class LibraryAccessService(IDbContextFactory<SnugshelfDbContext> contexts, IItemVisibilityCache visibility, TimeProvider time)
{
    public async Task<LibraryAccessView?> GetAsync(Guid userId, CancellationToken cancellationToken)
    {
        await using var db = await contexts.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        if (!await db.Users.AnyAsync(u => u.Id == userId && !u.IsSystem, cancellationToken).ConfigureAwait(false))
            return null;
        return new LibraryAccessView(await LibraryIdsAsync(db, userId, cancellationToken).ConfigureAwait(false));
    }

    /// <summary>Setzt die vollständige Liste. <c>null</c> = User unbekannt, <c>false</c> im zweiten Wert = unbekannte Bibliothek.</summary>
    public async Task<(LibraryAccessView? View, bool LibrariesKnown)> SetAsync(
        Guid actorId, Guid userId, IReadOnlyList<Guid> libraryIds, string? ip, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(libraryIds);
        var wanted = libraryIds.Distinct().ToList();
        await using var db = await contexts.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        if (!await db.Users.AnyAsync(u => u.Id == userId && !u.IsSystem, cancellationToken).ConfigureAwait(false))
            return (null, true);
        var known = await db.Libraries.CountAsync(l => wanted.Contains(l.Id) && l.DeletingAt == null, cancellationToken).ConfigureAwait(false);
        if (known != wanted.Count)
            return (null, false);
        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
        var current = await db.UserLibraryAccess.Where(a => a.UserId == userId).ToListAsync(cancellationToken).ConfigureAwait(false);
        var removed = current.Where(a => !wanted.Contains(a.LibraryId)).ToList();
        var added = wanted.Where(id => current.All(a => a.LibraryId != id)).ToList();
        db.UserLibraryAccess.RemoveRange(removed);
        foreach (var id in added)
            db.UserLibraryAccess.Add(new UserLibraryAccess { UserId = userId, LibraryId = id });
        if (added.Count > 0 || removed.Count > 0)
        {
            var now = time.GetUtcNow();
            SecurityAuditService.Add(db, new SecurityAuditEntry(SecurityAuditKind.LibraryAccessChanged, new JsonObject
            {
                ["added"] = Ids(added),
                ["removed"] = Ids(removed.Select(a => a.LibraryId)),
            }, userId, actorId, ip), now);
            // Without Version, like ActivityBuffer: an access change must not conflict with a parallel sign-in (D157 (4)).
            var changedAt = SnugshelfDbContext.TruncateToMicroseconds(now);
            await db.Users.Where(u => u.Id == userId).ExecuteUpdateAsync(u => u.SetProperty(x => x.AccessChangedAt, changedAt), cancellationToken)
                .ConfigureAwait(false);
        }
        await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
        visibility.InvalidateUser(userId);
        return (new LibraryAccessView(await LibraryIdsAsync(db, userId, cancellationToken).ConfigureAwait(false)), true);
    }

    private static JsonArray Ids(IEnumerable<Guid> ids) => [.. ids.Order().Select(id => (JsonNode)id.ToString())];

    private static async Task<IReadOnlyList<Guid>> LibraryIdsAsync(SnugshelfDbContext db, Guid userId, CancellationToken cancellationToken) =>
        await db.UserLibraryAccess.AsNoTracking().Where(a => a.UserId == userId).Select(a => a.LibraryId).OrderBy(id => id)
            .ToListAsync(cancellationToken).ConfigureAwait(false);
}
