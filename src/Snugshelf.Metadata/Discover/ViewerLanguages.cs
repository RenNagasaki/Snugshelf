using Microsoft.EntityFrameworkCore;
using Snugshelf.Core.Metadata;
using Snugshelf.Core.Playback;
using Snugshelf.Data;
using Snugshelf.Metadata.Providers;
using Snugshelf.Metadata.Providers.Tmdb;

namespace Snugshelf.Metadata.Discover;

/// <summary>The server language (texts of TMDB details) and the viewer's trailer languages (<see cref="TrailerLanguages.Of"/>).</summary>
internal static class ViewerLanguages
{
    public static async Task<(string Server, IReadOnlyList<string> Trailers)> OfAsync(SnugshelfDbContext db, Guid userId, CancellationToken cancellationToken)
    {
        var server = MetadataLanguages.Resolve(null, await LibrarySettingKeys.ServerLanguageAsync(db, cancellationToken).ConfigureAwait(false));
        var prefs = await db.Users.AsNoTracking().Where(u => u.Id == userId).Select(u => u.PlaybackPrefs).FirstOrDefaultAsync(cancellationToken).ConfigureAwait(false);
        return (server, TrailerLanguages.Of(PlaybackJson.ReadPrefs(prefs).AudioLang, server));
    }
}
