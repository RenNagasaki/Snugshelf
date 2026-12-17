using Microsoft.EntityFrameworkCore;
using Snugshelf.Core.Entities;
using Snugshelf.Core.Items;
using Snugshelf.Core.Items.Kinds;
using Snugshelf.Data;
using Snugshelf.Data.Items;

namespace Snugshelf.Import.SelfImport;

/// <summary>Counters of the playlist part.</summary>
public sealed record PlaylistImportOutcome(long Playlists, long Entries, long Unmatched);

/// <summary>
/// Writes a user's source playlists (D155 (h)): one <c>Playlist</c> per source playlist, found again by
/// <c>Playlist.ImportKey</c>, so a repeated import replaces name and entries instead of adding a copy. Entries only for
/// matched source items the user sees (movies and episodes), in source order, each once, at most
/// <see cref="Playlist.MaxEntries"/>.
/// </summary>
public sealed class PlaylistImporter(IDbContextFactory<SnugshelfDbContext> contexts, IItemVisibilityCache visibility, TimeProvider time, IItemKinds kinds)
{
    public async Task<PlaylistImportOutcome> ImportAsync(
        Guid userId, IReadOnlyList<(string ImportKey, SourcePlaylist Playlist)> playlists, IReadOnlyDictionary<string, Guid> targets, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(playlists);
        ArgumentNullException.ThrowIfNull(targets);
        if (playlists.Count == 0 || await visibility.GetViewerAsync(userId, cancellationToken).ConfigureAwait(false) is not { } viewer)
            return new PlaylistImportOutcome(0, 0, 0);
        await using var db = await contexts.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        var candidates = playlists.SelectMany(p => p.Playlist.SourceItemKeys).Select(k => targets.TryGetValue(k, out var id) ? id : (Guid?)null)
            .OfType<Guid>().Distinct().ToList();
        var entryKinds = kinds.Playable.Where(k => kinds.Has(k, ItemKindFlags.Listed)).ToArray();
        var visible = new HashSet<Guid>();
        foreach (var chunk in candidates.Chunk(500))
        {
            var items = db.VisibleItemsFor(viewer);
            visible.UnionWith(await items.Where(i => chunk.Contains(i.Id) && entryKinds.Contains(i.Kind))
                .Select(i => i.Id).ToListAsync(cancellationToken).ConfigureAwait(false));
        }

        var now = time.GetUtcNow();
        long entries = 0;
        long unmatched = 0;
        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
        foreach (var (importKey, source) in playlists)
        {
            var ordered = new List<Guid>();
            foreach (var key in source.SourceItemKeys)
            {
                if (targets.TryGetValue(key, out var itemId) && visible.Contains(itemId))
                {
                    if (!ordered.Contains(itemId) && ordered.Count < Playlist.MaxEntries)
                        ordered.Add(itemId);
                }
                else
                {
                    unmatched++;
                }
            }
            var name = source.Title.Trim();
            name = name.Length == 0 ? importKey : name;
            name = name.Length <= Playlist.MaxNameLength ? name : name[..Playlist.MaxNameLength];
            var playlist = await db.Playlists.SingleOrDefaultAsync(p => p.UserId == userId && p.ImportKey == importKey, cancellationToken).ConfigureAwait(false);
            if (playlist is null)
            {
                playlist = new Playlist { UserId = userId, Name = name, CreatedAt = now, UpdatedAt = now, ImportKey = importKey };
                db.Playlists.Add(playlist);
            }
            else
            {
                playlist.Name = name;
                playlist.UpdatedAt = now;
                var playlistId = playlist.Id;
                await db.PlaylistEntries.Where(e => e.PlaylistId == playlistId).ExecuteDeleteAsync(cancellationToken).ConfigureAwait(false);
            }
            for (var i = 0; i < ordered.Count; i++)
                db.PlaylistEntries.Add(new PlaylistEntry { PlaylistId = playlist.Id, ItemId = ordered[i], Position = i, AddedAt = now });
            entries += ordered.Count;
        }
        await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
        return new PlaylistImportOutcome(playlists.Count, entries, unmatched);
    }
}
