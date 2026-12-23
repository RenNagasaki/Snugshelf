using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Snugshelf.Core.Entities;
using Snugshelf.Core.Items;
using Snugshelf.Core.Items.Kinds;
using Snugshelf.Core.Metadata;
using Snugshelf.Core.Problems;
using Snugshelf.Data;

namespace Snugshelf.Metadata.Items;

/// <summary>
/// What "Play" on an item starts (<c>GET /items/{id}/play-target</c>, D122). <see cref="SeasonId"/>,
/// <see cref="SeasonNumber"/> and <see cref="EpisodeNumber"/> describe an episode target (the season's own number);
/// <see cref="Resume"/> is <see cref="PlayTargetRules.Resumable"/> of the target's own state, <see cref="PositionTicks"/>
/// and <see cref="RuntimeSeconds"/> feed <see cref="PlayTargetRules.Progress"/>. <see cref="OpenSeasonId"/> only for a
/// show: the season a detail page opens (<see cref="PlayTargetRules.OpenSeason"/>).
/// </summary>
public sealed record PlayTargetView(
    Guid ItemId,
    Guid? SeasonId,
    int? SeasonNumber,
    int? EpisodeNumber,
    bool Resume,
    long PositionTicks,
    long? RuntimeSeconds,
    Guid? OpenSeasonId);

/// <summary>
/// The answer of <see cref="ItemService.PlayTargetAsync"/>: the target, or a failure whose 409 still carries the
/// season a show opens.
/// </summary>
public sealed record PlayTargetResult(PlayTargetView? Target, int Status, string? Code = null, string? Message = null, Guid? OpenSeasonId = null,
    ProblemText? Text = null, IReadOnlyList<ProblemField>? Fields = null) : IProblemOutcome;

/// <summary>Eine abspielbare Folge mit Nummern (Staffel aus dem Elternteil) und eigenem Gesehen-Stand.</summary>
public sealed record PlayCandidate(Guid Id, int? Season, int? Number, bool Watched);

/// <summary>A season of a show with its number, in the order <c>getItemChildren</c> answers.</summary>
public sealed record SeasonCandidate(Guid Id, int? Number);

/// <summary>Regeln von „Abspielen“ bei Serie und Staffel ohne DB (D122).</summary>
public static class PlayTargetRules
{
    public const string NothingToPlayCode = "item.nothing_to_play";

    /// <summary>Problem extension of the 409 <see cref="NothingToPlayCode"/> answer for a show.</summary>
    public const string OpenSeasonIdExtension = "openSeasonId";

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

    /// <summary>Whether Play continues at the position: a position and not watched.</summary>
    public static bool Resumable(long positionTicks, bool watched) => positionTicks > 0 && !watched;

    /// <summary>
    /// The season a show's detail page opens: the season of the last played episode, else the season of the play
    /// target, else the first season in <paramref name="seasons"/> order that is not season 0 (season 0 only when no
    /// other exists); <c>null</c> without seasons. A season id not in <paramref name="seasons"/> does not count.
    /// </summary>
    public static Guid? OpenSeason(IReadOnlyList<SeasonCandidate> seasons, Guid? lastPlayedSeasonId, Guid? targetSeasonId)
    {
        ArgumentNullException.ThrowIfNull(seasons);
        foreach (var preferred in new[] { lastPlayedSeasonId, targetSeasonId })
        {
            if (preferred is { } id && seasons.Any(s => s.Id == id))
                return id;
        }

        return (seasons.FirstOrDefault(s => s.Number != 0) ?? seasons.FirstOrDefault())?.Id;
    }

    /// <summary>
    /// The progress bar of the target, position over runtime clamped to 0..1; <c>null</c> when it does not resume
    /// (no position or watched) or has no runtime.
    /// </summary>
    public static double? Progress(PlayTargetView target)
    {
        ArgumentNullException.ThrowIfNull(target);
        if (!target.Resume || target.RuntimeSeconds is not > 0)
            return null;
        return Math.Clamp((double)target.PositionTicks / (target.RuntimeSeconds.Value * TimeSpan.TicksPerSecond), 0, 1);
    }
}

public sealed partial class ItemService
{
    /// <summary>
    /// By role (D165): a playable role (film, episode, clip) is the item itself when a file is there. A group or series:
    /// <see cref="PlayTargetRules.Pick"/> over the visible entries with a file. Unsichtbar, entfernt oder eine Art ohne
    /// Beschreibung → 404, nichts abspielbar → 409 <c>item.nothing_to_play</c>
    /// (for a show with <see cref="PlayTargetResult.OpenSeasonId"/>). The target carries season, numbers, resume state,
    /// position and runtime, a show also the season to open.
    /// </summary>
    public async Task<PlayTargetResult> PlayTargetAsync(ItemViewer viewer, Guid id, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(viewer);
        await using var db = await contexts.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        var readable = Readable(db, viewer, includeRemoved: false);
        var item = await readable.Where(i => i.Id == id).Select(i => new { i.Id, i.Kind }).SingleOrDefaultAsync(cancellationToken).ConfigureAwait(false);
        if (item is null || kinds.RoleOf(item.Kind) is not { } role)
            return new PlayTargetResult(null, StatusCodes.Status404NotFound, ItemErrors.NotFound, "Item not found.");
        var userId = viewer.UserId;
        var playable = ItemQueries.WithPresentFile(db, readable);
        Guid? targetId;
        if (role.IsPlayable())
        {
            targetId = await playable.AnyAsync(i => i.Id == id, cancellationToken).ConfigureAwait(false) ? id : null;
        }
        else
        {
            var groups = kinds.WithRole(ItemKindRole.SeriesGroup);
            var entries = kinds.WithRole(ItemKindRole.SeriesEntry);
            var seasons = role == ItemKindRole.SeriesGroup
                ? readable.Where(s => s.Id == id)
                : readable.Where(s => s.ParentId == id && groups.Contains(s.Kind));
            var candidates = await (from e in playable
                                    join s in seasons on e.ParentId equals s.Id
                                    where entries.Contains(e.Kind)
                                    select new PlayCandidate(e.Id, s.IndexNumber, e.IndexNumber,
                                        db.UserItemStates.Any(st => st.UserId == userId && st.ItemId == e.Id && st.Watched)))
                .ToListAsync(cancellationToken).ConfigureAwait(false);
            targetId = PlayTargetRules.Pick(candidates);
        }

        var target = targetId is { } found ? await TargetAsync(db, viewer, readable, found, cancellationToken).ConfigureAwait(false) : null;
        var openSeason = role == ItemKindRole.Series
            ? await OpenSeasonAsync(db, readable, userId, id, target?.SeasonId, cancellationToken).ConfigureAwait(false)
            : null;
        return target is null
            ? new PlayTargetResult(null, StatusCodes.Status409Conflict, PlayTargetRules.NothingToPlayCode, "Nothing to play.", openSeason)
            : new PlayTargetResult(target with { OpenSeasonId = openSeason }, StatusCodes.Status200OK);
    }

    private async Task<PlayTargetView?> TargetAsync(SnugshelfDbContext db, ItemViewer viewer, IQueryable<Item> readable, Guid targetId,
        CancellationToken cancellationToken)
    {
        var target = await readable.SingleOrDefaultAsync(i => i.Id == targetId, cancellationToken).ConfigureAwait(false);
        if (target is null)
            return null;
        var card = (await CardsAsync(db, viewer, [target], cancellationToken).ConfigureAwait(false))[0];
        var isEntry = kinds.RoleOf(target.Kind) == ItemKindRole.SeriesEntry;
        var groups = kinds.WithRole(ItemKindRole.SeriesGroup);
        var season = isEntry && target.ParentId is { } parentId
            ? await readable.Where(s => s.Id == parentId && groups.Contains(s.Kind)).Select(s => new { s.Id, s.IndexNumber })
                .SingleOrDefaultAsync(cancellationToken).ConfigureAwait(false)
            : null;
        var state = card.UserState;
        return new PlayTargetView(
            target.Id,
            season?.Id,
            season?.IndexNumber,
            isEntry ? target.IndexNumber : null,
            PlayTargetRules.Resumable(state.PositionTicks, state.Watched),
            state.PositionTicks,
            card.RuntimeSeconds,
            null);
    }

    /// <summary>
    /// <see cref="PlayTargetRules.OpenSeason"/> over the visible seasons of <paramref name="showId"/> in the order of
    /// <see cref="ChildrenAsync"/> and the season of the visible episode the user played last.
    /// </summary>
    private async Task<Guid?> OpenSeasonAsync(SnugshelfDbContext db, IQueryable<Item> readable, Guid userId, Guid showId, Guid? targetSeasonId,
        CancellationToken cancellationToken)
    {
        var groups = kinds.WithRole(ItemKindRole.SeriesGroup);
        var entries = kinds.WithRole(ItemKindRole.SeriesEntry);
        var seasons = await readable.Where(s => s.ParentId == showId && groups.Contains(s.Kind))
            .OrderBy(s => s.IndexNumber).ThenBy(s => s.SortKey).ThenBy(s => s.Id)
            .Select(s => new SeasonCandidate(s.Id, s.IndexNumber))
            .ToListAsync(cancellationToken).ConfigureAwait(false);
        if (seasons.Count == 0)
            return null;
        var lastPlayed = await (from episode in readable
                                join season in readable on episode.ParentId equals season.Id
                                join state in db.UserItemStates.AsNoTracking() on episode.Id equals state.ItemId
                                where season.ParentId == showId && groups.Contains(season.Kind) && entries.Contains(episode.Kind)
                                      && state.UserId == userId && state.LastPlayedAt != null
                                orderby state.LastPlayedAt descending
                                select (Guid?)season.Id)
            .FirstOrDefaultAsync(cancellationToken).ConfigureAwait(false);
        return PlayTargetRules.OpenSeason(seasons, lastPlayed, targetSeasonId);
    }
}
