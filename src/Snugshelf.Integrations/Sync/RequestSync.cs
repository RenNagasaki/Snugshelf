using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Snugshelf.Core.Entities;
using Snugshelf.Core.Events;
using Snugshelf.Core.Integrations;
using Snugshelf.Core.Notices;
using Snugshelf.Core.Requests;
using Snugshelf.Data;
using Snugshelf.Integrations.Arr;
using Snugshelf.Integrations.Requests;

namespace Snugshelf.Integrations.Sync;

/// <summary>What one run did (tests, log).</summary>
public sealed record RequestSyncResult(int Resent, int Available, int Failed, int Checked, IReadOnlyList<Guid> InstancesFailed)
{
    public static RequestSyncResult Idle { get; } = new(0, 0, 0, 0, []);
}

/// <summary>
/// One run of the request sync (timer <c>request-sync</c>, D146, REQUESTS "Sync"). Without <c>Approved</c> or <c>Sent</c>
/// requests and without held entries (D148) it makes no call. <c>Approved</c> requests go back through
/// <see cref="IRequestService.ResendAsync"/>. Each instance holding <c>Sent</c> requests gets one bulk entry call
/// (<see cref="ArrEntryLoader"/>) and the queue pages, an instance with held entries only the queue pages; a failed
/// instance keeps its last queue snapshot (<see cref="RequestDownloadStore"/>) and changes no status. Status writes are
/// conditional updates on <c>Version</c>, each followed by <c>request-changed</c>.
/// </summary>
public sealed partial class RequestSync(
    IDbContextFactory<SnugshelfDbContext> contexts,
    ArrInstanceConnections connections,
    ArrEntryLoader entries,
    ArrApi api,
    IRequestService requests,
    IRequestAvailabilityCheck availability,
    IDiscoverTitles titles,
    IAdminNotices notices,
    IEventBus events,
    RequestDownloadStore downloads,
    TimeProvider time,
    IOptions<RequestSyncOptions> options,
    ILogger<RequestSync> logger) : IDisposable
{
    private const int MaxQueuePages = 100;

    private readonly SemaphoreSlim _run = new(1, 1);

    public async Task<RequestSyncResult> RunAsync(CancellationToken cancellationToken)
    {
        await _run.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            return await RunOnceAsync(cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            _run.Release();
        }
    }

    private async Task<RequestSyncResult> RunOnceAsync(CancellationToken cancellationToken)
    {
        List<MediaRequest> open;
        Dictionary<Guid, HashSet<int>> held;
        await using (var db = await contexts.CreateDbContextAsync(cancellationToken).ConfigureAwait(false))
        {
            open = await db.MediaRequests.AsNoTracking()
                .Where(r => r.Status == MediaRequestStatus.Approved || r.Status == MediaRequestStatus.Sent)
                .ToListAsync(cancellationToken).ConfigureAwait(false);
            held = await HeldEntriesAsync(db, cancellationToken).ConfigureAwait(false);
        }
        if (open.Count == 0 && held.Count == 0)
        {
            downloads.Retain(new HashSet<Guid>());
            return RequestSyncResult.Idle;
        }

        var resent = 0;
        foreach (var approved in open.Where(r => r.Status == MediaRequestStatus.Approved).OrderBy(r => r.CreatedAt))
        {
            if (await requests.ResendAsync(approved.Id, cancellationToken).ConfigureAwait(false) is not (null or MediaRequestStatus.Approved))
                resent++;
        }

        var counts = new Counts();
        var sent = open.Where(r => r.Status == MediaRequestStatus.Sent).ToList();
        foreach (var orphan in sent.Where(r => r.ServiceId is null))
            await FailAsync(orphan, RequestErrors.ArrInstanceGone, "The *arr instance of the request was deleted.", counts, cancellationToken).ConfigureAwait(false);

        var byInstance = sent.Where(r => r.ServiceId is not null).GroupBy(r => r.ServiceId!.Value)
            .ToDictionary(g => g.Key, g => g.ToList());
        var queued = byInstance.Keys.Union(held.Keys).Order().ToList();
        var instances = queued.Count == 0
            ? []
            : (await connections.LoadAsync(null, cancellationToken).ConfigureAwait(false)).ToDictionary(i => i.Instance.Id);
        var failedInstances = new List<Guid>();
        foreach (var instanceId in queued)
        {
            var requestsOf = byInstance.GetValueOrDefault(instanceId) ?? [];
            if (!instances.TryGetValue(instanceId, out var instance))
            {
                foreach (var request in requestsOf)
                    await FailAsync(request, RequestErrors.ArrInstanceGone, "The *arr instance of the request was deleted.", counts, cancellationToken).ConfigureAwait(false);
                continue;
            }
            if (!await SyncInstanceAsync(instance, requestsOf, held.GetValueOrDefault(instanceId) ?? [], counts, cancellationToken).ConfigureAwait(false))
                failedInstances.Add(instanceId);
        }
        downloads.Retain(queued.ToHashSet());
        return new RequestSyncResult(resent, counts.Available, counts.Failed, counts.Checked, failedInstances);
    }

    /// <summary>
    /// Held entry ids per instance (D148): fresh <see cref="ExternalHolding"/> rows of instances with a request target, the
    /// rows Discover reads, so a held title shows its download without any request.
    /// </summary>
    private async Task<Dictionary<Guid, HashSet<int>>> HeldEntriesAsync(SnugshelfDbContext db, CancellationToken cancellationToken)
    {
        var cutoff = Now() - ExternalHolding.MaxAge;
        var rows = await db.ExternalHoldings.AsNoTracking()
            .Where(e => e.SyncedAt >= cutoff && db.ExternalServiceTargets.Any(t => t.ServiceId == e.ServiceId))
            .Select(e => new { e.ServiceId, e.ExternalEntryKey })
            .ToListAsync(cancellationToken).ConfigureAwait(false);
        return rows.GroupBy(r => r.ServiceId).ToDictionary(g => g.Key,
            g => g.Select(r => ArrKeys.TryParse(r.ExternalEntryKey, out var entry) ? entry : (int?)null).OfType<int>().ToHashSet());
    }

    /// <summary>
    /// One instance: bulk entries (only with sent requests), the queue of sent and held entries, then each request.
    /// <c>false</c> when the instance did not answer.
    /// </summary>
    private async Task<bool> SyncInstanceAsync(
        ArrInstanceConnection instance, List<MediaRequest> sent, IReadOnlySet<int> held, Counts counts, CancellationToken cancellationToken)
    {
        ArrBulkEntries? bulk = null;
        try
        {
            if (sent.Count > 0)
                bulk = await entries.LoadResourcesAsync(instance, cancellationToken).ConfigureAwait(false);
            var connection = instance.Connection
                ?? throw new ArrApiException(ArrErrors.ApiKeyUnreadable, "The stored API key cannot be decrypted.");
            var entryIds = sent.Select(EntryOf).OfType<int>().Union(held).ToHashSet();
            var records = await QueueAsync(connection, entryIds, cancellationToken).ConfigureAwait(false);
            downloads.Set(instance.Instance.Id, RequestSyncRules.Downloads(instance.Instance.Id, instance.Kind, records, entryIds));
        }
        catch (ArrApiException e)
        {
            LogInstanceFailed(logger, e, instance.Instance.Id, e.Code);
            return false;
        }
        if (bulk is null)
            return true;

        var movies = bulk.Movies.GroupBy(m => m.Id).ToDictionary(g => g.Key, g => g.First());
        var series = bulk.Series.GroupBy(s => s.Id).ToDictionary(g => g.Key, g => g.First());
        foreach (var request in sent)
        {
            var movie = EntryOf(request) is { } m && instance.Kind == ArrKind.Radarr ? movies.GetValueOrDefault(m) : null;
            var show = EntryOf(request) is { } s && instance.Kind == ArrKind.Sonarr ? series.GetValueOrDefault(s) : null;
            if (movie is null && show is null)
            {
                await FailAsync(request, RequestErrors.ArrEntryGone, "The *arr entry of the request was removed.", counts, cancellationToken).ConfigureAwait(false);
                continue;
            }
            var current = await RefreshAiredAsync(request, cancellationToken).ConfigureAwait(false);
            if (!RequestSyncRules.ArrComplete(current, movie, show))
                continue;
            await CheckPresenceAsync(current, counts, cancellationToken).ConfigureAwait(false);
        }
        return true;
    }

    /// <summary>The *arr entry id of a sent request; a key the *arr code did not write counts as no entry.</summary>
    private static int? EntryOf(MediaRequest request) => ArrKeys.TryParse(request.ExternalEntryKey, out var entry) ? entry : null;

    /// <summary>The queue pages of the instance; the entry filter only while the id list stays short.</summary>
    private async Task<List<ArrQueueRecord>> QueueAsync(ArrConnection connection, IReadOnlySet<int> entryIds, CancellationToken cancellationToken)
    {
        var settings = options.Value;
        var filter = entryIds.Count <= settings.QueueFilterLimit ? entryIds.Order().ToList() : [];
        var records = new List<ArrQueueRecord>();
        for (var page = 1; page <= MaxQueuePages; page++)
        {
            var answer = await api.GetQueuePageAsync(connection, page, settings.QueuePageSize, filter, cancellationToken).ConfigureAwait(false);
            records.AddRange(answer.Records ?? []);
            if ((answer.Records?.Count ?? 0) == 0 || page * settings.QueuePageSize >= answer.TotalRecords)
                break;
        }
        return records;
    }

    /// <summary>*arr is complete: local presence in the request quality turns it <c>Available</c>, checked at most hourly.</summary>
    private async Task CheckPresenceAsync(MediaRequest request, Counts counts, CancellationToken cancellationToken)
    {
        var now = Now();
        if (request.LastCheckedAt is { } last && now - last < options.Value.PresenceCheck)
            return;
        counts.Checked++;
        var present = false;
        if (request.Kind == DiscoverKind.Movie || RequestSyncRules.AiredEpisodes(request) is not null)
        {
            var presence = await availability.PresenceAsync(null, request.Kind, RequestTitleIds.Of(request), request.Is4K,
                request.Kind == DiscoverKind.Movie ? null : RequestSyncRules.AiredEpisodes(request), cancellationToken).ConfigureAwait(false);
            present = RequestSyncRules.LocallyPresent(request, presence);
        }

        await using var db = await contexts.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        if (!present)
        {
            await db.MediaRequests.Where(r => r.Id == request.Id && r.Status == MediaRequestStatus.Sent)
                .ExecuteUpdateAsync(u => u.SetProperty(r => r.LastCheckedAt, now), cancellationToken).ConfigureAwait(false);
            return;
        }
        var changed = await db.MediaRequests.Where(r => r.Id == request.Id && r.Status == MediaRequestStatus.Sent && r.Version == request.Version)
            .ExecuteUpdateAsync(u => u
                .SetProperty(r => r.Status, MediaRequestStatus.Available)
                .SetProperty(r => r.AvailableAt, now)
                .SetProperty(r => r.LastCheckedAt, now)
                .SetProperty(r => r.Version, r => r.Version + 1), cancellationToken).ConfigureAwait(false);
        if (changed == 0)
            return;
        counts.Available++;
        events.Publish(new RequestChangedClientEvent(request.UserId, request.Id, RequestChangedClientEvent.StatusOf(MediaRequestStatus.Available)));
        events.Publish(new RequestBecameAvailable(request.Id, request.UserId, request.Kind, RequestTitleIds.Of(request), request.Is4K));
    }

    /// <summary>
    /// New aired episodes from the catalogue for a season without any, at most daily; a catalogue outage keeps the old data,
    /// and without an active catalogue provider no provider is asked (D169 (5)).
    /// </summary>
    private async Task<MediaRequest> RefreshAiredAsync(MediaRequest request, CancellationToken cancellationToken)
    {
        var now = Now();
        if (!RequestSyncRules.NeedsAiredRefresh(request, now, options.Value.AiredRefresh))
            return request;
        var title = await titles.GetTitleAsync(DiscoverKind.Show, RequestTitleIds.Of(request), includeAiredEpisodes: true, cancellationToken).ConfigureAwait(false);
        if (title.Value is not { } show)
            return request;
        var aired = request.Seasons!.ToDictionary(s => s, s => show.Seasons.FirstOrDefault(t => t.Number == s)?.AiredEpisodes?.Order().ToList() ?? []);
        await using var db = await contexts.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        await db.MediaRequests.Where(r => r.Id == request.Id && r.Status == MediaRequestStatus.Sent)
            .ExecuteUpdateAsync(u => u.SetProperty(r => r.AiredEpisodes, aired).SetProperty(r => r.AiredEpisodesAt, now), cancellationToken).ConfigureAwait(false);
        request.AiredEpisodes = aired;
        request.AiredEpisodesAt = now;
        return request;
    }

    private async Task FailAsync(MediaRequest request, string code, string message, Counts counts, CancellationToken cancellationToken)
    {
        await using (var db = await contexts.CreateDbContextAsync(cancellationToken).ConfigureAwait(false))
        {
            var changed = await db.MediaRequests.Where(r => r.Id == request.Id && r.Status == MediaRequestStatus.Sent && r.Version == request.Version)
                .ExecuteUpdateAsync(u => u
                    .SetProperty(r => r.Status, MediaRequestStatus.Failed)
                    .SetProperty(r => r.FailureCode, code)
                    .SetProperty(r => r.Version, r => r.Version + 1), cancellationToken).ConfigureAwait(false);
            if (changed == 0)
                return;
        }
        counts.Failed++;
        LogRequestFailed(logger, request.Id, code);
        events.Publish(new RequestChangedClientEvent(request.UserId, request.Id, RequestChangedClientEvent.StatusOf(MediaRequestStatus.Failed)));
        await notices.RaiseAsync(AdminNoticeSeverity.Warning, RequestErrors.SendFailedNotice, request.Id.ToString("D"),
            $"Request \"{request.Title}\": {message}", cancellationToken).ConfigureAwait(false);
    }

    public void Dispose() => _run.Dispose();

    private DateTimeOffset Now() => SnugshelfDbContext.TruncateToMicroseconds(time.GetUtcNow());

    private sealed class Counts
    {
        public int Available { get; set; }

        public int Failed { get; set; }

        public int Checked { get; set; }
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "Request sync: *arr instance {InstanceId} did not answer ({Code}), keeping its last queue snapshot")]
    private static partial void LogInstanceFailed(ILogger logger, Exception exception, Guid instanceId, string code);

    [LoggerMessage(Level = LogLevel.Information, Message = "Request sync: request {RequestId} failed ({Code})")]
    private static partial void LogRequestFailed(ILogger logger, Guid requestId, string code);
}

/// <summary>
/// The timer <c>request-sync</c> and <see cref="IRequestSync"/>. <see cref="SyncLoopService{TSync, TResult}.Trigger"/>
/// (webhook <c>Grab</c> and <c>Download</c>) asks for a debounced run before the interval ends.
/// </summary>
public sealed class RequestSyncService(
    IServiceProvider services,
    TimeProvider time,
    IOptions<RequestSyncOptions> options,
    ILogger<RequestSyncService> logger)
    : SyncLoopService<RequestSync, RequestSyncResult>(services, time,
        new RequestSyncSchedule(time, options.Value.Interval, options.Value.Debounce, options.Value.MaxDelay), options.Value.PollInterval, logger),
    IRequestSync
{
    protected override string Timer => "request-sync";

    protected override Task<RequestSyncResult> RunAsync(RequestSync sync, CancellationToken cancellationToken) => sync.RunAsync(cancellationToken);
}
