using Microsoft.EntityFrameworkCore;
using Snugshelf.Core.Items;
using Snugshelf.Core.Metadata;
using Snugshelf.Data;

namespace Snugshelf.Metadata.Items;

/// <summary>Loads the <see cref="ItemViewerContext"/> of a user: one user row and the server's metadata language.</summary>
public static class ItemViewerContexts
{
    public static async Task<ItemViewerContext> LoadAsync(SnugshelfDbContext db, Guid userId, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(db);
        var user = await db.Users.AsNoTracking().Where(u => u.Id == userId).Select(u => new { u.Locale, u.ThemeOwnLanguage })
            .SingleOrDefaultAsync(cancellationToken).ConfigureAwait(false);
        var server = await LibrarySettingKeys.ServerLanguageAsync(db, cancellationToken).ConfigureAwait(false);
        return new ItemViewerContext(UiLanguages.Effective(user?.Locale, server), user?.ThemeOwnLanguage ?? false);
    }
}
