using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Snugshelf.Core.Entities;
using Snugshelf.Core.Items;
using Snugshelf.Core.Metadata;

namespace Snugshelf.Metadata.Items;

/// <summary>Was „Abspielen“ an einem Item startet (<c>GET /items/{id}/play-target</c>, D122).</summary>
public sealed record PlayTargetView(Guid ItemId);

/// <summary>Eine abspielbare Folge mit Nummern (Staffel aus dem Elternteil) und eigenem Gesehen-Stand.</summary>
public sealed record PlayCandidate(Guid Id, int? Season, int? Number, bool Watched);

/// <summary>Regeln von „Abspielen“ bei Serie und Staffel ohne DB (D122).</summary>
public static class PlayTargetRules
{
    public const string NothingToPlayCode = "item.nothing_to_play";

    /// <summary>
    /// Die erste ungesehene Folge in (Staffel, Folge)-Reihenfolge, ohne Nummer am Ende, Gleichstand nach Id. Ist alles
    /// gesehen, wieder die erste. Specials (Staffel 0) nur, wenn es sonst keine Folge gibt.
    /// </summary>
    public static Guid? Pick(IEnumerable<PlayCandidate> episodes)
    {
        ArgumentNullException.ThrowIfNull(episodes);
        var all = episodes.ToList();
        var regular = all.Where(e => e.Season != 0).ToList();
        var ordered = (regular.Count > 0 ? regular : all)
            .OrderBy(e => e.Season ?? int.MaxValue).ThenBy(e => e.Number ?? int.MaxValue).ThenBy(e => e.Id).ToList();
        return (ordered.FirstOrDefault(e => !e.Watched) ?? ordered.FirstOrDefault())?.Id;
    }
}

public sealed partial class ItemService
{
    /// <summary>
    /// Film, Episode und Clip: das Item selbst, wenn eine Datei da ist. Staffel und Serie: <see cref="PlayTargetRules.Pick"/> über
    /// die sichtbaren Folgen mit Datei. Unsichtbar oder entfernt → 404, nichts abspielbar → 409 <c>item.nothing_to_play</c>.
    /// </summary>
    public async Task<ItemResult<PlayTargetView>> PlayTargetAsync(ItemViewer viewer, Guid id, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(viewer);
        await using var db = await contexts.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        var readable = Readable(db, viewer, includeRemoved: false);
        var item = await readable.Where(i => i.Id == id).Select(i => new { i.Id, i.Kind }).SingleOrDefaultAsync(cancellationToken).ConfigureAwait(false);
        if (item is null)
            return ItemResult<PlayTargetView>.Fail(StatusCodes.Status404NotFound, ItemErrors.NotFound, "Item not found.");
        var userId = viewer.UserId;
        var playable = ItemQueries.WithPresentFile(db, readable);
        Guid? target;
        if (item.Kind is ItemKind.Movie or ItemKind.Episode or ItemKind.Clip)
        {
            target = await playable.AnyAsync(i => i.Id == id, cancellationToken).ConfigureAwait(false) ? id : null;
        }
        else
        {
            var seasons = item.Kind == ItemKind.Season
                ? readable.Where(s => s.Id == id)
                : readable.Where(s => s.ParentId == id && s.Kind == ItemKind.Season);
            var candidates = await (from e in playable
                                    join s in seasons on e.ParentId equals s.Id
                                    where e.Kind == ItemKind.Episode
                                    select new PlayCandidate(e.Id, s.IndexNumber, e.IndexNumber,
                                        db.UserItemStates.Any(st => st.UserId == userId && st.ItemId == e.Id && st.Watched)))
                .ToListAsync(cancellationToken).ConfigureAwait(false);
            target = PlayTargetRules.Pick(candidates);
        }
        return target is { } found
            ? new ItemResult<PlayTargetView>(new PlayTargetView(found), StatusCodes.Status200OK)
            : ItemResult<PlayTargetView>.Fail(StatusCodes.Status409Conflict, PlayTargetRules.NothingToPlayCode, "Nothing to play.");
    }
}
