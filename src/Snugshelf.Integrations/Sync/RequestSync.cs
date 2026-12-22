using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Snugshelf.Addons.Abstractions.Requests;
using Snugshelf.Addons.Abstractions.Services;
using Snugshelf.Core.Entities;
using Snugshelf.Core.Events;
using Snugshelf.Core.Notices;
using Snugshelf.Core.Requests;
using Snugshelf.Data;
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
/// <see cref="IRequestService.ResendAsync"/>. Each service of an active request backend (<see cref="RequestBackendStates"/>)
/// holding <c>Sent</c> requests gets one entry state call (<see cref="IRequestBackend.GetEntryStatesAsync"/>) and one queue
/// call for the entry keys of its sent requests and held entries, a service with held entries only the queue call. A failed
/// service keeps its last queue snapshot (<see cref="RequestDownloadStore"/>) and changes no status; an inactive service is
/// skipped and its requests keep their state. Status writes are conditional updates on <c>Version</c>, each followed by
/// <c>request-changed</c>.
/// </summary>
public sealed partial class RequestSync(
    IDbContextFactory<SnugshelfDbContext> contexts,
    RequestBackendStates backends,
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
        Dictionary<Guid, List<string>> held;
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

        var byService = sent.Where(r => r.ServiceId is not null).GroupBy(r => r.ServiceId!.Value)
            .ToDictionary(g => g.Key, g => g.ToList());
        var queued = byService.Keys.Union(held.Keys).Order().ToList();
        var state = queued.Count == 0 ? RequestBackendState.None : await backends.TakeStateAsync(cancellationToken).ConfigureAwait(false);
        var existing = await ExistingAsync([.. byService.Keys.Where(id => state.ForService(id) is null)], cancellationToken).ConfigureAwait(false);
        var (active, failedServices) = (new HashSet<Guid>(), new List<Guid>());
        foreach (var serviceId in queued)
        {
            var requestsOf = byService.GetValueOrDefault(serviceId) ?? [];
            if (state.ForService(serviceId) is { } backend)
            {
                active.Add(serviceId);
                if (!await SyncServiceAsync(backend.Backend, backend.Services[serviceId], requestsOf, held.GetValueOrDefault(serviceId) ?? [], counts,
                        cancellationToken).ConfigureAwait(false))
                    failedServices.Add(serviceId);
                continue;
            }
            if (existing.Contains(serviceId))
            {
                if (requestsOf.Count > 0)
                    LogServiceInactive(logger, serviceId);
                continue;
            }
            foreach (var request in requestsOf)
                await FailAsync(request, RequestErrors.ArrInstanceGone, "The *arr instance of the request was deleted.", counts, cancellationToken).ConfigureAwait(false);
        }
        downloads.Retain(active);
        return new RequestSyncResult(resent, counts.Available, counts.Failed, counts.Checked, failedServices);
    }

    /// <summary>
    /// Held entry keys per service (D148): fresh <see cref="ExternalHolding"/> rows of services with a request target, the
    /// rows Discover reads, so a held title shows its download without any request.
    /// </summary>
    private async Task<Dictionary<Guid, List<string>>> HeldEntriesAsync(SnugshelfDbContext db, CancellationToken cancellationToken)
    {
        var cutoff = Now() - ExternalHolding.MaxAge;
        var rows = await db.ExternalHoldings.AsNoTracking()
            .Where(e => e.SyncedAt >= cutoff && db.ExternalServiceTargets.Any(t => t.ServiceId == e.ServiceId))
            .Select(e => new { e.ServiceId, e.ExternalEntryKey })
            .ToListAsync(cancellationToken).ConfigureAwait(false);
        return rows.GroupBy(r => r.ServiceId).ToDictionary(g => g.Key, g => g.Select(r => r.ExternalEntryKey).ToList());
    }

    /// <summary>Which of <paramref name="serviceIds"/> still have a row.</summary>
    private async Task<HashSet<Guid>> ExistingAsync(List<Guid> serviceIds, CancellationToken cancellationToken)
    {
        if (serviceIds.Count == 0)
            return [];
        await using var db = await contexts.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        return [.. await db.ExternalServices.AsNoTracking().Where(s => serviceIds.Contains(s.Id)).Select(s => s.Id)
            .ToListAsync(cancellationToken).ConfigureAwait(false)];
    }

    /// <summary>
    /// One service: the entry states (only with sent requests that have an entry key), the queue of sent and held entries,
    /// then each request. <c>false</c> when the service did not answer.
    /// </summary>
    private async Task<bool> SyncServiceAsync(
        IRequestBackend backend, ServiceRecord service, List<MediaRequest> sent, IReadOnlyCollection<string> held, Counts counts,
        CancellationToken cancellationToken)
    {
        var queries = sent.Where(r => r.ExternalEntryKey is not null).ToDictionary(r => r.Id, QueryOf);
        IReadOnlyDictionary<RequestEntryQuery, RequestEntryState> states = new Dictionary<RequestEntryQuery, RequestEntryState>();
        if (queries.Count > 0)
        {
            var answer = await backend.GetEntryStatesAsync(service, [.. queries.Values.Distinct()], cancellationToken).ConfigureAwait(false);
            if (!answer.IsOk)
            {
                LogServiceFailed(logger, service.Id, answer.Code);
                return false;
            }
            states = answer.Value!;
        }

        var entryKeys = sent.Select(r => r.ExternalEntryKey).OfType<string>().Union(held, StringComparer.Ordinal)
            .Order(StringComparer.Ordinal).ToList();
        IReadOnlyList<RequestDownload> current = [];
        if (entryKeys.Count > 0)
        {
            var queue = await backend.GetQueueAsync(service, entryKeys, cancellationToken).ConfigureAwait(false);
            if (!queue.IsOk)
            {
                LogServiceFailed(logger, service.Id, queue.Code);
                return false;
            }
            var asked = entryKeys.ToHashSet(StringComparer.Ordinal);
            current = [.. queue.Value!.Where(q => asked.Contains(q.EntryKey)).DistinctBy(q => q.EntryKey, StringComparer.Ordinal)
                .Select(q => new RequestDownload(service.Id, q.EntryKey, q.Progress, q.EstimatedCompletion))];
        }
        downloads.Set(service.Id, current);

        foreach (var request in sent)
        {
            // A query the answer leaves out changes nothing this run.
            RequestEntryState? entryState = queries.TryGetValue(request.Id, out var query)
                ? states.TryGetValue(query, out var answered) ? answered : null
                : RequestEntryState.Gone;
            if (entryState is null)
                continue;
            if (entryState == RequestEntryState.Gone)
            {
                await FailAsync(request, RequestErrors.ArrEntryGone, "The *arr entry of the request was removed.", counts, cancellationToken).ConfigureAwait(false);
                continue;
            }
            var refreshed = await RefreshAiredAsync(request, cancellationToken).ConfigureAwait(false);
            if (entryState == RequestEntryState.Complete)
                await CheckPresenceAsync(refreshed, counts, cancellationToken).ConfigureAwait(false);
        }
        return true;
    }

    /// <summary>The entry query of a sent request: its entry key, content kind and, for a show, the requested seasons.</summary>
    private static RequestEntryQuery QueryOf(MediaRequest request) => RequestEntryQuery.Of(request.ExternalEntryKey!,
        RequestTargetKeys.ContentKindOf(request.Kind), request.Kind == DiscoverKind.Movie ? null : request.Seasons ?? []);

    /// <summary>The backend reports the entry complete: local presence in the request quality turns it <c>Available</c>, checked at most hourly.</summary>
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

    [LoggerMessage(Level = LogLevel.Warning, Message = "Request sync: service {ServiceId} did not answer ({Code}), keeping its last queue snapshot")]
    private static partial void LogServiceFailed(ILogger logger, Guid serviceId, string? code);

    [LoggerMessage(Level = LogLevel.Information, Message = "Request sync: service {ServiceId} is not active, its requests keep their state")]
    private static partial void LogServiceInactive(ILogger logger, Guid serviceId);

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
