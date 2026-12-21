using System.Globalization;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Snugshelf.Addons.Abstractions.Catalogue;
using Snugshelf.Addons.Abstractions.Providers;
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
using Snugshelf.Metadata.Discover;
using Snugshelf.Metadata.Providers.Tmdb;
using Snugshelf.Metadata.Refresh;

namespace Snugshelf.Metadata.Notifications;

/// <summary>
/// Job <c>episode-air-check</c> (D155 (e), D169 (11)): every episode of a show on any watchlist (local show with a catalogue id,
/// or a <c>WatchlistWish</c> show) that its catalogue provider reports as aired in
/// <c>(ServerSettings.EpisodeAirCheckedThrough, today]</c> in <c>Server:TimeZone</c> notifies each watcher once when the air
/// date is not before the watcher's watchlist date. Dedupe key and payload: <c>aired:&lt;key&gt;:&lt;s&gt;x&lt;e&gt;</c> with
/// <c>tmdbId</c> for TMDB titles (as before), <c>aired:&lt;provider&gt;:&lt;key&gt;:&lt;s&gt;x&lt;e&gt;</c> with
/// <c>catalogueId</c> for every other provider. Specials (season 0) never notify. The first run only records today. A provider
/// outage fails the job without moving the date, so the next run checks the same window (the dedupe keys absorb the
/// repeat). Without any active catalogue provider nothing can be checked and the date moves on; shows of an inactive
/// provider are skipped.
/// </summary>
public sealed partial class EpisodeAirCheckJob(
    IDbContextFactory<SnugshelfDbContext> contexts,
    CatalogueAccess catalogue,
    IItemVisibilityCache visibility,
    INotificationPublisher publisher,
    SnugshelfSettings settings,
    TimeProvider time,
    ILogger<EpisodeAirCheckJob> logger,
    IItemKinds kinds) : IJobHandler
{
    /// <summary>Payload key of the catalogue id of an aired episode of a provider other than TMDB.</summary>
    public const string CatalogueIdPayloadKey = "catalogueId";

    // The dedupe key and payload of TMDB titles predate catalogue providers; existing notifications keep deduplicating.
    private const string LegacyProviderId = TmdbCatalogueProvider.ProviderId;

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
        var snapshot = await catalogue.SnapshotAsync(cancellationToken).ConfigureAwait(false);
        var anyActive = catalogue.Registry.AnyActive(snapshot);
        if (EpisodeAirRules.Window(checkedThrough, today) is not { } window || !anyActive)
        {
            if (!anyActive)
                counters["catalogue-missing"] = 1;
            await MarkCheckedAsync(today, cancellationToken).ConfigureAwait(false);
            return counters;
        }

        var watchers = await WatchersAsync(cancellationToken).ConfigureAwait(false);
        foreach (var (catalogueId, showWatchers) in watchers)
        {
            if (catalogue.ActiveProvider(snapshot, catalogueId.Provider) is not { } provider)
                continue;
            counters["shows"]++;
            IReadOnlyList<CatalogueAiredEpisode>? aired;
            try
            {
                aired = await provider.GetAiredEpisodesAsync(
                    new CatalogueAiredQuery { Key = catalogueId.Key, From = window.Start.AddDays(1), To = window.End }, cancellationToken).ConfigureAwait(false);
            }
            catch (ProviderUnavailableException e)
            {
                throw new JobFailedException(MetadataRefreshJobHandler.ProviderUnavailableNotice, $"{catalogueId.Provider} did not answer for show {catalogueId}: {e.Message}");
            }
            foreach (var episode in (aired ?? []).Where(e => e.SeasonNumber > 0 && window.Contains(e.AirDate))
                         .DistinctBy(e => (e.SeasonNumber, e.EpisodeNumber)).OrderBy(e => e.SeasonNumber).ThenBy(e => e.EpisodeNumber))
            {
                counters["episodes"]++;
                foreach (var watcher in showWatchers)
                {
                    if (!EpisodeAirRules.Notifies(episode.AirDate, watcher.Since, zone))
                        continue;
                    if (await publisher.PublishAsync(Draft(watcher, catalogueId, episode), cancellationToken).ConfigureAwait(false))
                        counters["notifications"]++;
                }
            }
        }
        await MarkCheckedAsync(today, cancellationToken).ConfigureAwait(false);
        LogChecked(logger, window.Start, window.End, counters["shows"], counters["notifications"]);
        return counters;
    }

    private static NotificationDraft Draft(Watcher watcher, CatalogueId catalogueId, CatalogueAiredEpisode episode)
    {
        var legacy = catalogueId.Provider == LegacyProviderId;
        var payload = new JsonObject
        {
            [NotificationPayloadKeys.Season] = episode.SeasonNumber,
            [NotificationPayloadKeys.Episode] = episode.EpisodeNumber,
            [NotificationPayloadKeys.AirDate] = episode.AirDate.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
        };
        if (legacy)
            payload[NotificationPayloadKeys.TmdbId] = catalogueId.Key;
        else
            payload[CatalogueIdPayloadKey] = catalogueId.ToString();
        var title = legacy ? catalogueId.Key : catalogueId.Provider + ":" + catalogueId.Key;
        return new NotificationDraft(
            watcher.UserId,
            NotificationKinds.EpisodeAired,
            string.Create(CultureInfo.InvariantCulture, $"aired:{title}:{episode.SeasonNumber}x{episode.EpisodeNumber}"),
            payload,
            TargetItemId: watcher.ShowId,
            TargetLibraryId: watcher.LibraryId,
            TargetKind: DiscoverKind.Show,
            TargetCatalogueId: catalogueId);
    }

    /// <summary>Watchers per catalogue id: local shows the watcher can see, and wishes; one entry per user and show.</summary>
    private async Task<Dictionary<CatalogueId, List<Watcher>>> WatchersAsync(CancellationToken cancellationToken)
    {
        await using var db = await contexts.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        // System view: each watcher's own view is checked below.
        var items = db.VisibleItemsFor(ItemViewer.Admin(Guid.Empty));
        var series = kinds.WithRole(ItemKindRole.Series);
        var providers = catalogue.Registry.All.Select(p => p.Id).ToList();
        var local = await (from s in db.UserItemStates.AsNoTracking()
                           where s.WatchlistAddedAt != null
                           join i in items on s.ItemId equals i.Id
                           where series.Contains(i.Kind)
                           select new { s.UserId, Since = s.WatchlistAddedAt!.Value, ShowId = i.Id, i.LibraryId, i.EffectiveAgeRating })
            .ToListAsync(cancellationToken).ConfigureAwait(false);
        var showIds = local.Select(l => l.ShowId).Distinct().ToList();
        var externalIds = new List<(Guid ItemId, string Provider, string Value)>();
        foreach (var chunk in showIds.Chunk(500))
        {
            externalIds.AddRange((await db.ExternalIds.AsNoTracking().Where(e => chunk.Contains(e.ItemId) && providers.Contains(e.Provider))
                .Select(e => new { e.ItemId, e.Provider, e.Value }).ToListAsync(cancellationToken).ConfigureAwait(false))
                .Select(e => (e.ItemId, e.Provider, e.Value)));
        }
        var catalogueIds = externalIds.GroupBy(e => e.ItemId)
            .Select(g => (g.Key, Id: catalogue.Registry.CatalogueIdOf(g.Select(e => KeyValuePair.Create(e.Provider, e.Value.Trim())))))
            .Where(g => g.Id is not null)
            .ToDictionary(g => g.Key, g => g.Id!.Value);
        var wishes = await db.WatchlistWishes.AsNoTracking().Where(w => w.Kind == DiscoverKind.Show)
            .Select(w => new { w.UserId, w.CatalogueProvider, w.CatalogueKey, w.AddedAt }).ToListAsync(cancellationToken).ConfigureAwait(false);

        var result = new Dictionary<CatalogueId, List<Watcher>>();
        var seen = new HashSet<(CatalogueId, Guid)>();
        foreach (var row in local.OrderBy(r => r.Since))
        {
            if (!catalogueIds.TryGetValue(row.ShowId, out var id)
                || await visibility.GetViewerAsync(row.UserId, cancellationToken).ConfigureAwait(false) is not { } viewer
                || !viewer.CanSee(row.LibraryId, row.EffectiveAgeRating) || !seen.Add((id, row.UserId)))
                continue;
            Add(id, new Watcher(row.UserId, row.Since, row.ShowId, row.LibraryId, row.EffectiveAgeRating));
        }
        foreach (var wish in wishes.OrderBy(w => w.AddedAt))
        {
            var id = CatalogueId.FromStored(wish.CatalogueProvider, wish.CatalogueKey);
            if (seen.Add((id, wish.UserId)))
                Add(id, new Watcher(wish.UserId, wish.AddedAt, null, null, null));
        }
        return result;

        void Add(CatalogueId id, Watcher watcher)
        {
            if (!result.TryGetValue(id, out var list))
                result[id] = list = [];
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
