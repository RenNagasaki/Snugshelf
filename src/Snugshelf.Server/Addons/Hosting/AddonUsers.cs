using Microsoft.EntityFrameworkCore;
using Snugshelf.Addons.Abstractions.Items;
using Snugshelf.Core.Entities;
using Snugshelf.Data;

namespace Snugshelf.Server.Addons.Hosting;

/// <summary><see cref="IAddonUsers"/> (contract 1.8.0), the same for every addon.</summary>
public sealed class AddonUsers(IDbContextFactory<SnugshelfDbContext> contexts) : IAddonUsers
{
    public async Task<AddonViewer?> GetViewerAsync(Guid userId, CancellationToken cancellationToken = default)
    {
        await using var db = await contexts.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        return await db.Users.Where(u => u.Id == userId && !u.IsSystem).Select(u => new AddonViewer(u.Id, u.Role == UserRole.Admin))
            .SingleOrDefaultAsync(cancellationToken).ConfigureAwait(false);
    }
}
