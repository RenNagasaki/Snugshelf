using Microsoft.EntityFrameworkCore;
using Snugshelf.Data;

namespace Snugshelf.Metadata.Images;

/// <summary><c>User.TokenGeneration</c> für signierte Bild-URLs (Bilder, Fotos, Discover-Poster), 0 für unbekannte User.</summary>
internal static class TokenGenerations
{
    public static Task<long> OfAsync(SnugshelfDbContext db, Guid userId, CancellationToken cancellationToken) =>
        db.Users.AsNoTracking().Where(u => u.Id == userId).Select(u => u.TokenGeneration).FirstOrDefaultAsync(cancellationToken);
}
