using System.Globalization;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Snugshelf.Core.Catalogue;
using Snugshelf.Core.Configuration;
using Snugshelf.Core.Entities;
using Snugshelf.Core.Items;
using Snugshelf.Core.Items.Kinds;
using Snugshelf.Core.Jobs;
using Snugshelf.Core.Metadata;
using Snugshelf.Core.Notifications;
using Snugshelf.Core.Requests;
using Snugshelf.Core.Scheduling;
using Snugshelf.Data;
using Snugshelf.Data.Items;
using Snugshelf.Data.Notifications;
using Snugshelf.Metadata.Providers;
using Snugshelf.Metadata.Refresh;

namespace Snugshelf.Metadata.Notifications;

/// <summary>
/// Job <c>episode-air-check</c> (D155 (e)): every episode of a show on any watchlist (local show with a TMDB id, or a
/// <c>WatchlistWish</c> show) whose TMDB air date lies in <c>(ServerSettings.EpisodeAirCheckedThrough, today]</c> in
/// <c>Server:TimeZone</c> notifies each watcher once (dedupe <c>aired:&lt;tmdbId&gt;:&lt;s&gt;x&lt;e&gt;</c>) when the air
/// date is not before the watcher's watchlist date. The first run only records today. TMDB titles come through the
/// cached <see cref="IDiscoverTitles"/>, seasons once per run; TMDB down fails the job without moving the date, so the
/// next run checks the same window (the dedupe keys absorb the repeat). Without a TMDB key nothing can be checked and
/// the date moves on.
/// </summary>
public sealed partial class EpisodeAirCheckJob(
    IDbContextFactory<SnugshelfDbContext> contexts,
    IDiscoverTitles titles,
    ITmdbClientProvider tmdb,
    IItemVisibilityCache visibility,
    INotificationPublisher publisher,
    SnugshelfSettings settings,
    TimeProvider time,
    ILogger<EpisodeAirCheckJob> logger,
    IItemKinds kinds) : IJobHandler
{
    public string Kind => JobKinds.EpisodeAirCheck;

    private sealed record Watcher(Guid UserId, DateTimeOffset Since, Guid? ShowId, Guid? LibraryId, int? AgeRating);

    public async Task RunAsync(IJobContext context, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        var counters = await CheckAsync(cancellationToken).ConfigureAwait(false);
        context.SetResult(counters);
    }

    /// <summary>One check; returns the counters of the run.</summary>
    public async Task<IReadOnlyDictionary<string, long>> CheckAsync(CancellationToken cancellationToken)
    {
        var zone = CronPlan.Zone(settings.Server.TimeZone);
        var today = EpisodeAirRules.DateIn(time.GetUtcNow(), zone);
        var counters = new Dictionary<string, long>(StringComparer.Ordinal) { ["shows"] = 0, ["episodes"] = 0, ["notifications"] = 0 };
        DateOnly? checkedThrough;
        await using (var db = await contexts.CreateDbContextAsync(cancellationToken).ConfigureAwait(false))
        {
            checkedThrough = await db.ServerSettings.AsNoTracking().Where(s => s.Id == Snugshelf.Core.Entities.ServerSettings.SingletonId)
                .Select(s => s.EpisodeAirCheckedThrough).SingleAsync(cancellationToken).ConfigureAwait(false);
        }
        if (checkedThrough is { } done && done >= today)
            return counters;
        if (EpisodeAirRules.Window(checkedThrough, today) is not { } window || tmdb.Client is not { } client)
        {
            if (tmdb.Client is null)
                counters["tmdb-missing"] = 1;
            await MarkCheckedAsync(today, cancellationToken).ConfigureAwait(false);
            return counters;
        }

        var watchers = await WatchersAsync(cancellationToken).ConfigureAwait(false);
        foreach (var (tmdbId, showWatchers) in watchers)
        {
            counters["shows"]++;
            var title = CatalogueId.TryCreate(TransitionalCatalogue.TmdbProviderId, tmdbId, out var catalogueId)
                ? await titles.GetTitleAsync(DiscoverKind.Show, catalogueId, includeAiredEpisodes: false, cancellationToken).ConfigureAwait(false)
                : RequestResult<DiscoverTitle>.Fail(400, CatalogueErrors.IdInvalid, "Not a TMDB id.");
            if (title.Value is not { } show)
            {
                if (title.Status == 404 || title.Status == 400)
                    continue;
                throw new JobFailedException(MetadataRefreshJobHandler.ProviderUnavailableNotice, $"TMDB did not answer for show {tmdbId}.");
            }
            foreach (var seasonNumber in EpisodeAirRules.CandidateSeasons(show.Seasons, window))
            {
                (MetadataRecord Season, IReadOnlyList<TmdbEpisode> Episodes)? season;
                try
                {
                    season = await client.GetSeasonAsync(tmdbId, seasonNumber, MetadataLanguages.Default, cancellationToken).ConfigureAwait(false);
                }
                catch (TmdbUnavailableException e)
                {
                    throw new JobFailedException(MetadataRefreshJobHandler.ProviderUnavailableNotice, e.Message);
                }
                foreach (var episode in season?.Episodes ?? [])
                {
                    if (episode.Record.ReleaseDate is not { } aired || !window.Contains(aired))
                        continue;
                    counters["episodes"]++;
                    foreach (var watcher in showWatchers)
                    {
                        if (!EpisodeAirRules.Notifies(aired, watcher.Since, zone))
                            continue;
                        if (await publisher.PublishAsync(Draft(watcher, tmdbId, episode.Season, episode.Episode, aired), cancellationToken).ConfigureAwait(false))
                            counters["notifications"]++;
                    }
                }
            }
        }
        await MarkCheckedAsync(today, cancellationToken).ConfigureAwait(false);
        LogChecked(logger, window.Start, window.End, counters["shows"], counters["notifications"]);
        return counters;
    }

    private static NotificationDraft Draft(Watcher watcher, string tmdbId, int season, int episode, DateOnly aired) => new(
        watcher.UserId,
        NotificationKinds.EpisodeAired,
        string.Create(CultureInfo.InvariantCulture, $"aired:{tmdbId}:{season}x{episode}"),
        new JsonObject
        {
            [NotificationPayloadKeys.TmdbId] = tmdbId,
            [NotificationPayloadKeys.Season] = season,
            [NotificationPayloadKeys.Episode] = episode,
            [NotificationPayloadKeys.AirDate] = aired.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
        },
        TargetItemId: watcher.ShowId,
        TargetLibraryId: watcher.LibraryId,
        TargetKind: DiscoverKind.Show,
        TargetCatalogueId: TransitionalCatalogue.Tmdb(tmdbId));

    /// <summary>Watchers per TMDB id: local shows the watcher can see, and wishes; one entry per user and show.</summary>
    private async Task<Dictionary<string, List<Watcher>>> WatchersAsync(CancellationToken cancellationToken)
    {
        await using var db = await contexts.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        // System view: each watcher's own view is checked below.
        var items = db.VisibleItemsFor(ItemViewer.Admin(Guid.Empty));
        var series = kinds.WithRole(ItemKindRole.Series);
        var local = await (from s in db.UserItemStates.AsNoTracking()
                           where s.WatchlistAddedAt != null
                           join i in items on s.ItemId equals i.Id
                           where series.Contains(i.Kind)
                           join e in db.ExternalIds.AsNoTracking() on i.Id equals e.ItemId
                           where e.Provider == TransitionalCatalogue.TmdbProviderId
                           select new { s.UserId, Since = s.WatchlistAddedAt!.Value, ShowId = i.Id, i.LibraryId, i.EffectiveAgeRating, TmdbId = e.Value })
            .ToListAsync(cancellationToken).ConfigureAwait(false);
        var wishes = await db.WatchlistWishes.AsNoTracking().Where(w => w.Kind == DiscoverKind.Show && w.CatalogueProvider == TransitionalCatalogue.TmdbProviderId)
            .Select(w => new { w.UserId, TmdbId = w.CatalogueKey, w.AddedAt }).ToListAsync(cancellationToken).ConfigureAwait(false);

        var result = new Dictionary<string, List<Watcher>>(StringComparer.Ordinal);
        var seen = new HashSet<(string, Guid)>();
        foreach (var row in local.OrderBy(r => r.Since))
        {
            if (await visibility.GetViewerAsync(row.UserId, cancellationToken).ConfigureAwait(false) is not { } viewer
                || !viewer.CanSee(row.LibraryId, row.EffectiveAgeRating) || !seen.Add((row.TmdbId, row.UserId)))
                continue;
            Add(row.TmdbId, new Watcher(row.UserId, row.Since, row.ShowId, row.LibraryId, row.EffectiveAgeRating));
        }
        foreach (var wish in wishes.OrderBy(w => w.AddedAt))
        {
            if (seen.Add((wish.TmdbId, wish.UserId)))
                Add(wish.TmdbId, new Watcher(wish.UserId, wish.AddedAt, null, null, null));
        }
        return result;

        void Add(string tmdbId, Watcher watcher)
        {
            if (!result.TryGetValue(tmdbId, out var list))
                result[tmdbId] = list = [];
            list.Add(watcher);
        }
    }

    private async Task MarkCheckedAsync(DateOnly today, CancellationToken cancellationToken)
    {
        await using var db = await contexts.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        await db.ServerSettings.Where(s => s.Id == Snugshelf.Core.Entities.ServerSettings.SingletonId)
            .ExecuteUpdateAsync(u => u.SetProperty(s => s.EpisodeAirCheckedThrough, today), cancellationToken).ConfigureAwait(false);
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "Episode air check ({Start}, {End}]: {Shows} shows, {Notifications} notifications")]
    private static partial void LogChecked(ILogger logger, DateOnly start, DateOnly end, long shows, long notifications);
}
