using Microsoft.EntityFrameworkCore;
using Snugshelf.Core.Entities;
using Snugshelf.Core.Items;
using Snugshelf.Core.Items.Kinds;
using Snugshelf.Data;
using Snugshelf.Data.Home;
using Snugshelf.Data.Items;

namespace Snugshelf.Streaming.Progress;

/// <summary>Eine Folge für „Nächste Folge“: Nummern (Staffel aus dem Elternteil), vorhandene Datei, eigener Gesehen-Stand.</summary>
public sealed record NextUpEpisode(Guid Id, Guid ShowId, int? Season, int? Number, bool HasFile, bool Watched);

/// <summary>Regeln von „Nächste Folge“ ohne DB (Plan <c>m3-progress</c>, M-1).</summary>
public static class NextUpRules
{
    /// <summary>Reihenfolge der Folgen: (Staffel, Folge), ohne Nummer ans Ende, Gleichstand nach Id.</summary>
    public static IOrderedEnumerable<NextUpEpisode> InOrder(IEnumerable<NextUpEpisode> episodes) =>
        episodes.OrderBy(e => e.Season ?? int.MaxValue).ThenBy(e => e.Number ?? int.MaxValue).ThenBy(e => e.Id);

    /// <summary>
    /// Zuletzt gesehen unter den Folgen mit dem jüngsten Event: die höchste in (Staffel, Folge)-Reihenfolge (Gleichstand
    /// entsteht, wenn eine ganze Staffel als gesehen markiert wurde).
    /// </summary>
    public static NextUpEpisode LastWatched(IEnumerable<NextUpEpisode> latest) => InOrder(latest).Last();

    /// <summary>
    /// Die erste ungesehene Folge nach <paramref name="lastWatched"/> mit vorhandener Datei, Staffel 0 (Specials)
    /// übersprungen; <c>null</c>, wenn keine mehr kommt.
    /// </summary>
    public static NextUpEpisode? Next(IEnumerable<NextUpEpisode> episodesOfShow, NextUpEpisode lastWatched)
    {
        ArgumentNullException.ThrowIfNull(lastWatched);
        var ordered = InOrder(episodesOfShow.Where(e => e.Season != 0 || e.Id == lastWatched.Id)).ToList();
        var index = ordered.FindIndex(e => e.Id == lastWatched.Id);
        if (index < 0)
        {
            // Nicht mehr in der Liste (z. B. unsichtbar geworden): nach Nummern einordnen.
            ordered.Add(lastWatched);
            ordered = [.. InOrder(ordered)];
            index = ordered.FindIndex(e => e.Id == lastWatched.Id);
        }
        return ordered.Skip(index + 1).FirstOrDefault(e => e.Season != 0 && e.HasFile && !e.Watched);
    }
}

/// <summary>
/// Hub „Nächste Folge“ (Platz 20, Plan <c>m3-progress</c>, M-1): je Serie die Folge mit dem jüngsten <c>Session</c>- oder
/// <c>Manual</c>-Event des Users als „zuletzt gesehen“, danach die erste ungesehene Folge (<see cref="NextUpRules"/>). Serien
/// mit einer Folge in „Weiterschauen“ fallen weg, die übrigen nach dem Zeitpunkt des Events absteigend, dann Id. Alles über
/// <c>VisibleItemsFor</c>, Specials (Staffel 0) zählen weder als zuletzt gesehen noch als nächste. With
/// <see cref="HomeContext.LibraryId"/> only shows of that library.
/// </summary>
public sealed class NextUpHub(IItemKinds kinds) : IHomeHub
{
    public const string Key = "next-up";

    /// <summary>So viele Serien je Abfrage der Folgen.</summary>
    private const int ShowBatch = 50;

    public int Order => 20;

    private sealed record Seen(Guid ShowId, Guid EpisodeId, int? Season, int? Number, DateTimeOffset At);

    public async Task<IReadOnlyList<HomeHubResult>> GetAsync(SnugshelfDbContext db, ItemViewer viewer, HomeContext context, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(db);
        ArgumentNullException.ThrowIfNull(viewer);
        ArgumentNullException.ThrowIfNull(context);
        var userId = viewer.UserId;
        var visible = context.InLibrary(db.VisibleItemsFor(viewer));
        var entries = kinds.WithRole(ItemKindRole.SeriesEntry);
        var groups = kinds.WithRole(ItemKindRole.SeriesGroup);

        // Je gesehener Folge (nicht Staffel 0) das jüngste Session- oder Manual-Event.
        var seen = await (from e in db.PlayEvents.AsNoTracking()
                          where e.UserId == userId && (e.Origin == PlayOrigin.Session || e.Origin == PlayOrigin.Manual)
                          join ep in visible on e.ItemId equals ep.Id
                          join s in visible on ep.ParentId equals s.Id
                          where entries.Contains(ep.Kind) && groups.Contains(s.Kind) && s.ParentId != null && s.IndexNumber != 0
                          group e by new { ShowId = s.ParentId!.Value, EpisodeId = ep.Id, Season = s.IndexNumber, Number = ep.IndexNumber } into g
                          select new Seen(g.Key.ShowId, g.Key.EpisodeId, g.Key.Season, g.Key.Number, g.Max(e => e.PlayedAt)))
            .ToListAsync(cancellationToken).ConfigureAwait(false);
        if (seen.Count == 0)
            return [];

        var shows = seen.GroupBy(s => s.ShowId)
            .Select(g =>
            {
                var at = g.Max(s => s.At);
                var latest = g.Where(s => s.At == at).Select(s => new NextUpEpisode(s.EpisodeId, s.ShowId, s.Season, s.Number, true, true));
                return (ShowId: g.Key, At: at, Last: NextUpRules.LastWatched(latest));
            })
            .OrderByDescending(s => s.At).ThenByDescending(s => s.ShowId).ToList();

        var continuing = (await ContinueWatchingHub.ItemsAsync(db, kinds, viewer, context, cancellationToken).ConfigureAwait(false)).ToHashSet();
        var result = new List<Guid>();
        foreach (var batch in shows.Chunk(ShowBatch))
        {
            var showIds = batch.Select(s => s.ShowId).ToList();
            var episodes = (await (from ep in visible
                                   join s in visible on ep.ParentId equals s.Id
                                   where entries.Contains(ep.Kind) && groups.Contains(s.Kind) && s.ParentId != null && showIds.Contains(s.ParentId.Value)
                                   select new NextUpEpisode(
                                       ep.Id,
                                       s.ParentId!.Value,
                                       s.IndexNumber,
                                       ep.IndexNumber,
                                       db.MediaVersions.Any(v => v.ItemId == ep.Id && v.RemovedAt == null
                                           && db.MediaFiles.Any(f => f.MediaVersionId == v.Id && f.MissingSince == null)),
                                       db.UserItemStates.Any(st => st.UserId == userId && st.ItemId == ep.Id && st.Watched)))
                    .ToListAsync(cancellationToken).ConfigureAwait(false))
                .ToLookup(e => e.ShowId);
            foreach (var show in batch)
            {
                var ofShow = episodes[show.ShowId].ToList();
                if (ofShow.Any(e => continuing.Contains(e.Id)))
                    continue;
                if (NextUpRules.Next(ofShow, show.Last) is { } next)
                    result.Add(next.Id);
                if (result.Count >= context.Limit)
                    return [new HomeHubResult(Key, null, result)];
            }
        }
        return result.Count == 0 ? [] : [new HomeHubResult(Key, null, result)];
    }
}
