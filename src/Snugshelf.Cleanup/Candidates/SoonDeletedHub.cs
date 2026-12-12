using Microsoft.EntityFrameworkCore;
using Snugshelf.Core.Cleanup;
using Snugshelf.Core.Entities;
using Snugshelf.Core.Items;
using Snugshelf.Data;
using Snugshelf.Data.Home;
using Snugshelf.Data.Items;

namespace Snugshelf.Cleanup.Candidates;

/// <summary>
/// Hub „Bald gelöscht“ (<see cref="CleanupHubs.SoonDeleted"/>, Review M-13, R-N3): <c>Pending</c>-Kandidaten an Items, die der
/// User sieht (<c>VisibleItemsFor</c>, also auch nach Altersfreigabe), nach <c>DeleteAt</c>. Ohne <c>NotifyOnly</c> (wird nie
/// fällig) und ohne <c>Executing</c>. Nur Item-IDs, die Karten baut <c>HomeEndpoints</c>. Platz 25 zwischen „Nächste Folge“ (20)
/// und „Zuletzt hinzugefügt“ (30). With <see cref="HomeContext.LibraryId"/> only items of that library.
/// </summary>
public sealed class SoonDeletedHub : IHomeHub
{
    public int Order => 25;

    public async Task<IReadOnlyList<HomeHubResult>> GetAsync(SnugshelfDbContext db, ItemViewer viewer, HomeContext context, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(db);
        ArgumentNullException.ThrowIfNull(viewer);
        ArgumentNullException.ThrowIfNull(context);
        var rows = await (from candidate in db.CleanupCandidates.AsNoTracking()
                          join item in context.InLibrary(db.VisibleItemsFor(viewer)) on candidate.ItemId equals item.Id
                          where candidate.State == CleanupCandidateState.Pending && candidate.Action != CleanupAction.NotifyOnly
                          select new { candidate.ItemId, candidate.DeleteAt })
            .ToListAsync(cancellationToken).ConfigureAwait(false);
        // SQLite sortiert DateTimeOffset nicht serverseitig; je Item zählt der früheste Termin (Versions-Kandidaten).
        var items = rows.GroupBy(r => r.ItemId).Select(g => (ItemId: g.Key, DeleteAt: g.Min(r => r.DeleteAt)))
            .OrderBy(r => r.DeleteAt).ThenBy(r => r.ItemId).Take(context.Limit).Select(r => r.ItemId).ToList();
        return items.Count == 0 ? [] : [new HomeHubResult(CleanupHubs.SoonDeleted, null, items)];
    }
}
