using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Snugshelf.Core.Catalogue;
using Snugshelf.Core.Data;
using Snugshelf.Core.Entities;
using Snugshelf.Core.Events;
using Snugshelf.Core.Integrations;
using Snugshelf.Core.Items;
using Snugshelf.Core.Notices;
using Snugshelf.Core.Requests;
using Snugshelf.Data;
using Snugshelf.Integrations.Arr;
using Snugshelf.Data.Requests;

namespace Snugshelf.Integrations.Requests;

/// <summary>
/// The request flow (D146, REQUESTS "Request flow"). The catalogue title is read before any lock. Every operation resolves
/// its request target and that target's service without a lock, takes its locks and re-resolves before any write; a
/// create, approve, retry or cancel whose service moved meanwhile releases and starts over, after
/// <see cref="MaxServiceRounds"/> rounds it answers 409 <c>item.conflict</c>. The create holds <c>media-request-user</c>,
/// <c>request-title</c> (the duplicate invariant of D146 (4) across every service) and <c>request-send</c> of the
/// service around the rights, quota, duplicate and presence checks and the insert; approve holds <c>request-send</c> and
/// <c>request-title</c> only when the seasons change; retry, resend and cancel hold <c>request-send</c>; without a
/// resolvable target no send lock is taken; decline holds none. Sending (the sending protocol): re-read under the lock,
/// commit <c>Approved</c> before the *arr call, send only when the re-resolved service is the locked one (otherwise the
/// row stays <c>Approved</c> for the next resend), then a conditional update to <c>Sent</c> or <c>Failed</c>.
/// <c>request-changed</c> goes out after the locks are released. The sync calls <see cref="ResendAsync"/>; this service
/// never calls the sync. <see cref="IRequestLockProbe"/> marks the points between resolve and lock and before the insert
/// for tests.
/// </summary>
internal sealed partial class RequestService(
    IDbContextFactory<SnugshelfDbContext> contexts,
    IJobLock locks,
    IDiscoverTitles titles,
    IRequestAvailabilityCheck availability,
    IArrRequestSender sender,
    IWatchlistWriter watchlist,
    IItemVisibilityCache visibility,
    IAdminNotices notices,
    IEventBus events,
    RequestViews views,
    IRequestLockProbe probe,
    TimeProvider time,
    ILogger<RequestService> logger) : IRequestService
{
    public const int PageSize = 50;

    private const int MaxRootFolderLength = ArrTargetSettings.MaxRootFolderLength;

    private const int MaxTags = 100;

    public const int MaxServiceRounds = 3;

    public async Task<RequestResult<RequestView>> CreateAsync(RequestActor actor, RequestCreate input, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(actor);
        ArgumentNullException.ThrowIfNull(input);
        if (!Enum.IsDefined(input.Kind) || string.IsNullOrWhiteSpace(input.CatalogueId))
            return Invalid<RequestView>("kind is movie or show and catalogueId is required.");
        if (!CatalogueId.TryParse(input.CatalogueId.Trim(), out var catalogueId))
            return Fail<RequestView>(StatusCodes.Status400BadRequest, CatalogueErrors.IdInvalid, "catalogueId is <provider>:<key>.");
        if (input.Kind == DiscoverKind.Movie && input.Seasons is not null)
            return Invalid<RequestView>("A movie request has no seasons.");
        if (OverridesInvalid(input.QualityProfileId, input.RootFolderPath, input.Tags) is { } invalid)
            return Invalid<RequestView>(invalid);

        var principal = await PrincipalAsync(actor, cancellationToken).ConfigureAwait(false);
        if (principal is null || !RequestRights.MayRequest(principal, input.Is4K))
            return Fail<RequestView>(StatusCodes.Status403Forbidden, RequestErrors.Forbidden, input.Is4K ? "You may not request 4K." : "You may not request titles.");
        var advanced = input.TargetId is not null || input.QualityProfileId is not null || input.RootFolderPath is not null || input.Tags is not null;
        if (advanced && !RequestRights.MayUseAdvanced(principal))
            return Fail<RequestView>(StatusCodes.Status403Forbidden, RequestErrors.AdvancedForbidden, "Choosing the request target, profile, root folder or tags needs the advanced right.");

        var found = await titles.GetTitleAsync(input.Kind, catalogueId, input.Kind == DiscoverKind.Show, cancellationToken).ConfigureAwait(false);
        if (found.Value is not { } title)
            return Fail<RequestView>(found.Status, found.Code ?? RequestErrors.NotFound, found.Message ?? "The title cannot be read.");
        if (!RequestableTitles.IsRequestable(title.CatalogueId))
            return Fail<RequestView>(StatusCodes.Status409Conflict, RequestErrors.NoTarget, "No request target serves titles of this catalogue provider.");
        IReadOnlyList<int>? asked = null;
        if (title.Kind == DiscoverKind.Show)
        {
            asked = RequestSeasons.Normalize(input.Seasons, [.. title.Seasons.Select(s => s.Number)]);
            if (asked is null)
                return Fail<RequestView>(StatusCodes.Status400BadRequest, RequestErrors.SeasonInvalid, "List at least one season that exists at TMDB.");
            if (RequestTitleIds.TvdbOf(title.AlternateIds) is null)
                return Fail<RequestView>(StatusCodes.Status409Conflict, RequestErrors.NoTvdb, "TMDB knows no TVDB id for this show, Sonarr cannot add it.");
        }

        var result = await UnderServiceLocksAsync(
            new RequestLockProbeContext(RequestLockOperation.Create, title.Kind, title.CatalogueId, null),
            (db, ct) => CreateTargetAsync(db, input, title.Kind, ct),
            service => [JobLockKeys.MediaRequestUser(actor.UserId), JobLockKeys.RequestTitle(title.Kind, title.CatalogueId), .. SendKeys(service, title.CatalogueId)],
            (service, ct) => CreateLockedAsync(actor, input, title, asked, service, ct),
            cancellationToken).ConfigureAwait(false);
        if (result.Value is not { } created)
            return Fail<RequestView>(result.Status, result.Code!, result.Message!);

        if (created.Status == MediaRequestStatus.Pending)
            events.Publish(new RequestChangedClientEvent(actor.UserId, created.Id, RequestChangedClientEvent.StatusOf(MediaRequestStatus.Pending)));
        if (await ViewerAsync(actor, cancellationToken).ConfigureAwait(false) is { } viewer)
            await watchlist.AddAsync(viewer, title, cancellationToken).ConfigureAwait(false);
        if (created.Status == MediaRequestStatus.Approved)
            return (await SendWithLockAsync(created.Id, title.Kind, title.CatalogueId, created.Version, title.IsAnime, actor, cancellationToken).ConfigureAwait(false)).View!;
        return await ViewAsync(actor, created.Id, cancellationToken).ConfigureAwait(false);
    }

    private sealed record Created(Guid Id, MediaRequestStatus Status, long Version);

    /// <summary>
    /// Steps 1, 4, 5 and 6 under the create locks: request target (re-resolved; <c>null</c> when its service is not
    /// <paramref name="lockedService"/>), rights, duplicates and presence, quota, insert.
    /// </summary>
    private async Task<RequestResult<Created>?> CreateLockedAsync(
        RequestActor actor, RequestCreate input, DiscoverTitle title, IReadOnlyList<int>? asked, Guid? lockedService, CancellationToken cancellationToken)
    {
        await using var db = await contexts.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        var target = await CreateTargetAsync(db, input, title.Kind, cancellationToken).ConfigureAwait(false);
        if (target?.ServiceId != lockedService)
            return null;
        var user = await db.Users.AsNoTracking().SingleOrDefaultAsync(u => u.Id == actor.UserId && !u.IsSystem, cancellationToken).ConfigureAwait(false);
        var principal = user is null ? null : RequestPrincipal.Of(user, actor.IsAdmin);
        if (principal is null || !RequestRights.MayRequest(principal, input.Is4K))
            return Fail<Created>(StatusCodes.Status403Forbidden, RequestErrors.Forbidden, "You may not request titles.");

        if (input.TargetId is not null && (target is null || !RequestTargetKeys.Fits(target, title.Kind, input.Is4K)))
            return Fail<Created>(StatusCodes.Status409Conflict, RequestErrors.TargetInvalid, "The request target does not exist or does not fit kind and quality.");
        if (target is null)
            return NoTarget<Created>(input.Is4K);
        var held = await HeldAsync(db, title.Kind, title.CatalogueId, title.AlternateIds, cancellationToken).ConfigureAwait(false);
        if (!input.Is4K && await HeldIn4KAsync(db, title.Kind, title.CatalogueId, target.ServiceId, held, cancellationToken).ConfigureAwait(false))
            return AlreadyAvailable<Created>();
        var heldInQuality = held.Where(h => h.Is4K == input.Is4K).ToList();

        var open = await db.MediaRequests.AsNoTracking().WhereOpen()
            .WhereTitle(title.Kind, title.CatalogueId).Where(r => r.Is4K == input.Is4K)
            .Select(r => r.Seasons).ToListAsync(cancellationToken).ConfigureAwait(false);
        List<int>? seasons = null;
        Dictionary<int, List<int>>? aired = null;
        if (title.Kind == DiscoverKind.Movie)
        {
            if (open.Count > 0)
                return Duplicate<Created>();
            var presence = await availability.PresenceAsync(null, DiscoverKind.Movie, title.CatalogueId, input.Is4K, null, cancellationToken).ConfigureAwait(false);
            if (presence.Title == LocalPresence.Full)
                return AlreadyAvailable<Created>();
            if (heldInQuality.Count > 0)
                return Duplicate<Created>();
        }
        else
        {
            var airedAsked = AiredOf(title, asked!);
            var presence = await availability.PresenceAsync(null, DiscoverKind.Show, title.CatalogueId, input.Is4K,
                airedAsked.ToDictionary(e => e.Key, e => (IReadOnlyCollection<int>)e.Value), cancellationToken).ConfigureAwait(false);
            var present = presence.Seasons.Where(s => s.Value == LocalPresence.Full).Select(s => s.Key).ToHashSet();
            var requested = open.SelectMany(s => s ?? []).Concat(heldInQuality.SelectMany(h => h.Seasons ?? [])).ToHashSet();
            var selection = RequestSeasons.Select(asked!, present, requested);
            if (selection.RefusalCode is { } code)
            {
                return code == RequestErrors.Duplicate
                    ? Fail<Created>(StatusCodes.Status409Conflict, code, "Every season is already requested in this quality.")
                    : AlreadyAvailable<Created>();
            }
            seasons = [.. selection.Requested];
            aired = seasons.ToDictionary(s => s, s => airedAsked[s]);
        }

        var now = Now();
        if (await RemainingAsync(db, principal, title.Kind, now, cancellationToken).ConfigureAwait(false) is { } remaining
            && RequestRights.Units(title.Kind, seasons) > remaining)
        {
            return Fail<Created>(StatusCodes.Status409Conflict, RequestErrors.QuotaExceeded,
                $"The {(title.Kind == DiscoverKind.Movie ? "movie" : "show")} quota leaves {remaining}.");
        }

        await probe.BeforeInsertAsync(new RequestLockProbeContext(RequestLockOperation.Create, title.Kind, title.CatalogueId, null), cancellationToken)
            .ConfigureAwait(false);
        var autoApprove = RequestRights.AutoApproves(principal, input.Is4K);
        var request = new MediaRequest
        {
            UserId = actor.UserId,
            Kind = title.Kind,
            CatalogueProvider = title.CatalogueId.Provider,
            CatalogueKey = title.CatalogueId.Key,
            AlternateIds = title.Kind == DiscoverKind.Show && title.AlternateIds is { Count: > 0 } alternate
                ? alternate.Where(e => !string.IsNullOrWhiteSpace(e.Value)).ToDictionary(e => e.Key, e => e.Value.Trim(), StringComparer.Ordinal)
                : null,
            Title = title.Title.Length <= MediaRequest.MaxTitleLength ? title.Title : title.Title[..MediaRequest.MaxTitleLength],
            Year = title.Year,
            PosterPath = title.PosterPath,
            Is4K = input.Is4K,
            Seasons = seasons,
            AiredEpisodes = aired,
            AiredEpisodesAt = aired is null ? null : now,
            Status = autoApprove ? MediaRequestStatus.Approved : MediaRequestStatus.Pending,
            TargetId = target.Id,
            TargetSettings = ArrRequestOverrides.ToColumn(new ArrRequestOverrides
            {
                QualityProfileId = input.QualityProfileId,
                RootFolderPath = input.RootFolderPath?.Trim(),
                Tags = input.Tags is null ? null : [.. input.Tags.Distinct().Order()],
            }),
            DecidedAt = autoApprove ? now : null,
            CreatedAt = now,
        };
        db.MediaRequests.Add(request);
        await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        return RequestResult<Created>.Ok(new Created(request.Id, request.Status, request.Version));
    }

    public async Task<RequestResult<RequestView>> ApproveAsync(RequestActor actor, Guid requestId, RequestDecision input, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(actor);
        ArgumentNullException.ThrowIfNull(input);
        if (!actor.IsAdmin)
            return Fail<RequestView>(StatusCodes.Status403Forbidden, RequestErrors.Forbidden, "Only admins approve requests.");
        if (OverridesInvalid(input.QualityProfileId, input.RootFolderPath, input.Tags) is { } invalid)
            return Invalid<RequestView>(invalid);
        var current = await ReadAsync(requestId, cancellationToken).ConfigureAwait(false);
        if (current is null)
            return NotFound<RequestView>();
        if (current.Kind == DiscoverKind.Movie && input.Seasons is not null)
            return Invalid<RequestView>("A movie request has no seasons.");

        DiscoverTitle? title = null;
        if (current.Kind == DiscoverKind.Show)
        {
            var found = await titles.GetTitleAsync(DiscoverKind.Show, RequestTitleIds.Of(current), input.Seasons is not null, cancellationToken).ConfigureAwait(false);
            // Without a catalogue provider an approval without a season change goes on from the stored request (D169 (5)).
            if (found.Value is null && !(found.Code == CatalogueErrors.FeatureUnavailable && input.Seasons is null))
                return Fail<RequestView>(found.Status, found.Code ?? RequestErrors.NotFound, found.Message ?? "The title cannot be read.");
            title = found.Value;
        }
        IReadOnlyList<int>? seasons = null;
        if (input.Seasons is not null)
        {
            seasons = RequestSeasons.Normalize(input.Seasons, [.. title!.Seasons.Select(s => s.Number)]);
            if (seasons is null)
                return Fail<RequestView>(StatusCodes.Status400BadRequest, RequestErrors.SeasonInvalid, "List at least one season that exists at TMDB.");
        }

        var catalogueId = RequestTitleIds.Of(current);
        var seasonsChange = seasons is not null && !seasons.SequenceEqual(current.Seasons ?? []);
        var result = await UnderServiceLocksAsync(
            new RequestLockProbeContext(RequestLockOperation.Approve, current.Kind, catalogueId, requestId),
            (db, ct) => DecisionTargetAsync(db, current, input.TargetId, ct),
            service => [.. seasonsChange ? [JobLockKeys.RequestTitle(current.Kind, catalogueId)] : Array.Empty<string>(), .. SendKeys(service, catalogueId)],
            async (service, ct) =>
            {
                var approved = await ApproveLockedAsync(actor, requestId, input, title, seasons, service, ct).ConfigureAwait(false);
                if (approved is null)
                    return null;
                if (approved.Value is not { } version)
                    return Fail<Decided>(approved.Status, approved.Code!, approved.Message!);
                var outcome = await SendLockedAsync(requestId, version, title?.IsAnime ?? false, service, ct).ConfigureAwait(false);
                return RequestResult<Decided>.Ok(new Decided(outcome, await ViewAsync(actor, requestId, ct).ConfigureAwait(false)));
            },
            cancellationToken).ConfigureAwait(false);
        return await PublishAsync(result, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// Approve under the send lock of <paramref name="lockedService"/>: <c>Pending|Failed -> Approved</c> with the version
    /// check, committed before sending; <c>null</c> (nothing written) when the decision's target is on another service.
    /// </summary>
    private async Task<RequestResult<long?>?> ApproveLockedAsync(
        RequestActor actor, Guid requestId, RequestDecision input, DiscoverTitle? title, IReadOnlyList<int>? seasons, Guid? lockedService,
        CancellationToken cancellationToken)
    {
        await using var db = await contexts.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        var request = await db.MediaRequests.SingleOrDefaultAsync(r => r.Id == requestId, cancellationToken).ConfigureAwait(false);
        if (request is null)
            return NotFound<long?>();
        if (request.Version != input.Version)
            return Conflict<long?>();
        if (request.Status is not (MediaRequestStatus.Pending or MediaRequestStatus.Failed))
            return InvalidState<long?>("Only pending or failed requests can be approved.");
        var resolved = await DecisionTargetAsync(db, request, input.TargetId, cancellationToken).ConfigureAwait(false);
        if (resolved?.ServiceId != lockedService)
            return null;

        var overrides = ArrRequestOverrides.Parse(request.TargetSettings) ?? new ArrRequestOverrides();
        if (input.TargetId is { } chosen)
        {
            if (resolved is null || !RequestTargetKeys.Fits(resolved, request.Kind, request.Is4K))
                return Fail<long?>(StatusCodes.Status409Conflict, RequestErrors.TargetInvalid, "The request target does not exist or does not fit kind and quality.");
            if (request.TargetId != chosen)
                overrides = new ArrRequestOverrides();
            request.TargetId = chosen;
        }
        else if (request.TargetId is null)
        {
            // The chosen request target is gone: its overrides go with it (fallback to the default).
            overrides = new ArrRequestOverrides();
        }
        var adminOverrides = input.QualityProfileId is not null || input.RootFolderPath is not null || input.Tags is not null;
        overrides = overrides with
        {
            QualityProfileId = input.QualityProfileId ?? overrides.QualityProfileId,
            RootFolderPath = input.RootFolderPath?.Trim() ?? overrides.RootFolderPath,
            Tags = input.Tags is null ? overrides.Tags : [.. input.Tags.Distinct().Order()],
        };
        request.TargetSettings = ArrRequestOverrides.ToColumn(overrides);
        if (resolved is null)
            return NoTarget<long?>(request.Is4K);
        if (request.TargetId is null && adminOverrides)
            request.TargetId = resolved.Id;
        if (!request.Is4K && await HeldIn4KAsync(db, request, resolved.ServiceId, cancellationToken).ConfigureAwait(false))
            return AlreadyAvailable<long?>();

        var now = Now();
        if (seasons is not null && !seasons.SequenceEqual(request.Seasons ?? []))
        {
            var others = await db.MediaRequests.AsNoTracking().WhereOpen()
                .WhereTitle(request.Kind, RequestTitleIds.Of(request)).Where(r => r.Id != request.Id && r.Is4K == request.Is4K)
                .Select(r => r.Seasons).ToListAsync(cancellationToken).ConfigureAwait(false);
            if (others.SelectMany(s => s ?? []).Intersect(seasons).Any())
                return Fail<long?>(StatusCodes.Status409Conflict, RequestErrors.Duplicate, "Another open request already holds one of these seasons in this quality.");
            request.Seasons = [.. seasons];
            request.AiredEpisodes = AiredOf(title!, seasons);
            request.AiredEpisodesAt = now;
        }
        await probe.BeforeInsertAsync(new RequestLockProbeContext(RequestLockOperation.Approve, request.Kind, RequestTitleIds.Of(request), request.Id),
            cancellationToken).ConfigureAwait(false);
        request.Status = MediaRequestStatus.Approved;
        request.FailureCode = null;
        request.DecidedByUserId = actor.UserId;
        request.DecidedAt = now;
        try
        {
            await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (DbUpdateConcurrencyException)
        {
            return Conflict<long?>();
        }
        return RequestResult<long?>.Ok(request.Version);
    }

    public async Task<RequestResult<RequestView>> RetryAsync(RequestActor actor, Guid requestId, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(actor);
        if (!actor.IsAdmin)
            return Fail<RequestView>(StatusCodes.Status403Forbidden, RequestErrors.Forbidden, "Only admins retry requests.");
        var current = await ReadAsync(requestId, cancellationToken).ConfigureAwait(false);
        if (current is null)
            return NotFound<RequestView>();
        if (current.Status != MediaRequestStatus.Failed)
            return InvalidState<RequestView>("Only failed requests can be retried.");
        var anime = false;
        if (current.Kind == DiscoverKind.Show)
        {
            var found = await titles.GetTitleAsync(DiscoverKind.Show, RequestTitleIds.Of(current), false, cancellationToken).ConfigureAwait(false);
            // Without a catalogue provider the retry goes on from the stored request, the anime rule unknown (D169 (5)).
            if (found.Value is null && found.Code != CatalogueErrors.FeatureUnavailable)
                return Fail<RequestView>(found.Status, found.Code ?? RequestErrors.NotFound, found.Message ?? "The title cannot be read.");
            anime = found.Value?.IsAnime ?? false;
        }

        var catalogueId = RequestTitleIds.Of(current);
        var result = await UnderServiceLocksAsync(
            new RequestLockProbeContext(RequestLockOperation.Retry, current.Kind, catalogueId, requestId),
            (db, ct) => ResolveTargetAsync(db, current, ct),
            service => SendKeys(service, catalogueId),
            async (service, ct) =>
            {
                var retried = await RetryLockedAsync(requestId, current.Version, service, ct).ConfigureAwait(false);
                if (retried is null)
                    return null;
                if (retried.Value is not { } version)
                    return Fail<Decided>(retried.Status, retried.Code!, retried.Message!);
                var outcome = await SendLockedAsync(requestId, version, anime, service, ct).ConfigureAwait(false);
                return RequestResult<Decided>.Ok(new Decided(outcome, await ViewAsync(actor, requestId, ct).ConfigureAwait(false)));
            },
            cancellationToken).ConfigureAwait(false);
        return await PublishAsync(result, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// The retry's write under the send lock of <paramref name="lockedService"/>: <c>Failed -> Approved</c>, committed before
    /// sending; <c>null</c> (nothing written) when the request's target is on another service.
    /// </summary>
    private async Task<RequestResult<long?>?> RetryLockedAsync(Guid requestId, long readVersion, Guid? lockedService, CancellationToken cancellationToken)
    {
        await using var db = await contexts.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        var request = await db.MediaRequests.SingleOrDefaultAsync(r => r.Id == requestId, cancellationToken).ConfigureAwait(false);
        if (request is null)
            return NotFound<long?>();
        if (request.Status != MediaRequestStatus.Failed)
            return request.Version == readVersion ? InvalidState<long?>("Only failed requests can be retried.") : Conflict<long?>();
        var resolved = await ResolveTargetAsync(db, request, cancellationToken).ConfigureAwait(false);
        if (resolved?.ServiceId != lockedService)
            return null;
        if (resolved is null)
            return NoTarget<long?>(request.Is4K);
        if (!request.Is4K && await HeldIn4KAsync(db, request, resolved.ServiceId, cancellationToken).ConfigureAwait(false))
            return AlreadyAvailable<long?>();
        await probe.BeforeInsertAsync(new RequestLockProbeContext(RequestLockOperation.Retry, request.Kind, RequestTitleIds.Of(request), request.Id),
            cancellationToken).ConfigureAwait(false);
        request.Status = MediaRequestStatus.Approved;
        request.FailureCode = null;
        try
        {
            await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (DbUpdateConcurrencyException)
        {
            return Conflict<long?>();
        }
        return RequestResult<long?>.Ok(request.Version);
    }

    public async Task<MediaRequestStatus?> ResendAsync(Guid requestId, CancellationToken cancellationToken)
    {
        var current = await ReadAsync(requestId, cancellationToken).ConfigureAwait(false);
        if (current is null || current.Status != MediaRequestStatus.Approved)
            return current?.Status;
        var anime = false;
        if (current.Kind == DiscoverKind.Show)
        {
            // A catalogue outage keeps the request Approved for the next run; without any catalogue provider it is sent like
            // an approval, from the stored request with the anime rule unknown (D169 (5)).
            var found = await titles.GetTitleAsync(DiscoverKind.Show, RequestTitleIds.Of(current), false, cancellationToken).ConfigureAwait(false);
            if (found.Value is null && found.Code != CatalogueErrors.FeatureUnavailable)
                return MediaRequestStatus.Approved;
            anime = found.Value?.IsAnime ?? false;
        }
        return (await SendWithLockAsync(requestId, current.Kind, RequestTitleIds.Of(current), current.Version, anime, null, cancellationToken).ConfigureAwait(false)).Status;
    }

    /// <summary>
    /// The resend branch: the send lock of the resolved service (none without a target), the send of the version the
    /// caller read, the view for <paramref name="viewer"/> still under the lock (a cancel waiting for the lock cannot remove
    /// the row before), then the event.
    /// </summary>
    private async Task<(MediaRequestStatus? Status, RequestResult<RequestView>? View)> SendWithLockAsync(
        Guid requestId, DiscoverKind kind, CatalogueId catalogueId, long version, bool anime, RequestActor? viewer, CancellationToken cancellationToken)
    {
        SendOutcome outcome;
        RequestResult<RequestView>? view = null;
        Guid? service;
        await using (var db = await contexts.CreateDbContextAsync(cancellationToken).ConfigureAwait(false))
        {
            var request = await db.MediaRequests.AsNoTracking().SingleOrDefaultAsync(r => r.Id == requestId, cancellationToken).ConfigureAwait(false);
            service = request is null ? null : (await ResolveTargetAsync(db, request, cancellationToken).ConfigureAwait(false))?.ServiceId;
        }
        await probe.AfterResolveAsync(new RequestLockProbeContext(RequestLockOperation.Send, kind, catalogueId, requestId), cancellationToken).ConfigureAwait(false);
        await using (await locks.AcquireAllAsync(SendKeys(service, catalogueId), cancellationToken).ConfigureAwait(false))
        {
            outcome = await SendLockedAsync(requestId, version, anime, service, cancellationToken).ConfigureAwait(false);
            if (viewer is not null)
                view = await ViewAsync(viewer, requestId, cancellationToken).ConfigureAwait(false);
        }
        await PublishAsync(outcome, cancellationToken).ConfigureAwait(false);
        return (outcome.Status, view);
    }

    /// <summary>What a send did; <see cref="Changed"/> is <c>null</c> when nothing was sent or the row moved on meanwhile.</summary>
    private sealed record SendOutcome(MediaRequestStatus? Status, MediaRequest? Changed, RequestSendResult? Result);

    /// <summary>An approve or retry: the send it made and the view read under the lock.</summary>
    private sealed record Decided(SendOutcome Outcome, RequestResult<RequestView> View);

    /// <summary>
    /// Steps 2 to 4 of the sending protocol under the send lock of <paramref name="lockedService"/> held by the caller: only
    /// an <c>Approved</c> row with <paramref name="version"/> whose target is still on that service is sent, outside any
    /// transaction, then updated on the same condition. A target on another service leaves the row <c>Approved</c>.
    /// </summary>
    private async Task<SendOutcome> SendLockedAsync(Guid requestId, long version, bool anime, Guid? lockedService, CancellationToken cancellationToken)
    {
        MediaRequest? request;
        ExternalServiceTarget? target;
        string userName;
        await using (var db = await contexts.CreateDbContextAsync(cancellationToken).ConfigureAwait(false))
        {
            request = await db.MediaRequests.AsNoTracking().SingleOrDefaultAsync(r => r.Id == requestId, cancellationToken).ConfigureAwait(false);
            if (request is null || request.Status != MediaRequestStatus.Approved || request.Version != version)
                return new SendOutcome(request?.Status, null, null);
            target = await ResolveTargetAsync(db, request, cancellationToken).ConfigureAwait(false);
            if (target is not null && target.ServiceId != lockedService)
            {
                LogServiceMoved(logger, requestId);
                return new SendOutcome(MediaRequestStatus.Approved, null, null);
            }
            userName = await db.Users.AsNoTracking().Where(u => u.Id == request.UserId).Select(u => u.Name).SingleOrDefaultAsync(cancellationToken).ConfigureAwait(false)
                ?? string.Empty;
        }
        if (target is not null && request.TargetId != target.Id)
            request.TargetSettings = null;

        RequestSendResult result;
        if (target is null)
            result = RequestSendResult.Failed(RequestErrors.NoTarget, $"There is no default request target for {(request.Is4K ? "4K" : "standard")} {KindName(request.Kind)}.");
        else
        {
            var settings = ArrInstanceService.TargetSettingsOf(target);
            var overrides = ArrRequestOverrides.Parse(request.TargetSettings) ?? new ArrRequestOverrides();
            result = await sender.SendAsync(new RequestSendInput(request, target, userName, anime,
                overrides.QualityProfileId ?? settings.QualityProfileId, overrides.RootFolderPath ?? settings.RootFolderPath, overrides.Tags ?? settings.Tags),
                cancellationToken).ConfigureAwait(false);
        }

        var now = Now();
        var entryKey = result.EntryId is { } entry ? ArrKeys.Format(entry) : null;
        int changed;
        await using (var db = await contexts.CreateDbContextAsync(cancellationToken).ConfigureAwait(false))
        {
            var row = db.MediaRequests.Where(r => r.Id == requestId && r.Status == MediaRequestStatus.Approved && r.Version == version);
            var fallback = target is not null && request.TargetId != target.Id;
            changed = await row.ExecuteUpdateAsync(u =>
            {
                u.SetProperty(r => r.Version, r => r.Version + 1);
                if (fallback)
                    u.SetProperty(r => r.TargetSettings, (string?)null);
                if (result.Success)
                {
                    u.SetProperty(r => r.Status, MediaRequestStatus.Sent);
                    u.SetProperty(r => r.ServiceId, result.InstanceId);
                    u.SetProperty(r => r.ExternalEntryKey, entryKey);
                    u.SetProperty(r => r.SentAt, now);
                    u.SetProperty(r => r.FailureCode, (string?)null);
                    u.SetProperty(r => r.LastCheckedAt, (DateTimeOffset?)null);
                }
                else
                {
                    u.SetProperty(r => r.Status, MediaRequestStatus.Failed);
                    u.SetProperty(r => r.FailureCode, result.FailureCode);
                }
            }, cancellationToken).ConfigureAwait(false);
        }
        var status = result.Success ? MediaRequestStatus.Sent : MediaRequestStatus.Failed;
        if (changed == 0)
            return new SendOutcome((await ReadAsync(requestId, cancellationToken).ConfigureAwait(false))?.Status, null, result);
        if (!result.Success)
            LogSendFailed(logger, requestId, result.FailureCode ?? string.Empty);
        request.Status = status;
        return new SendOutcome(status, request, result);
    }

    /// <summary>Step 5: after the locks, the event and for a failed send the admin notice (scope = request id).</summary>
    private async Task PublishAsync(SendOutcome outcome, CancellationToken cancellationToken)
    {
        if (outcome.Changed is not { } request || outcome.Status is not { } status)
            return;
        events.Publish(new RequestChangedClientEvent(request.UserId, request.Id, RequestChangedClientEvent.StatusOf(status)));
        if (status == MediaRequestStatus.Failed)
        {
            await notices.RaiseAsync(AdminNoticeSeverity.Warning, RequestErrors.SendFailedNotice, request.Id.ToString("D"),
                $"Request \"{request.Title}\": {outcome.Result?.Message}", cancellationToken).ConfigureAwait(false);
        }
    }

    /// <summary>Publishes an approve's or retry's send after the locks and answers its view.</summary>
    private async Task<RequestResult<RequestView>> PublishAsync(RequestResult<Decided> result, CancellationToken cancellationToken)
    {
        if (result.Value is not { } decided)
            return Fail<RequestView>(result.Status, result.Code!, result.Message!);
        await PublishAsync(decided.Outcome, cancellationToken).ConfigureAwait(false);
        return decided.View;
    }

    public async Task<RequestResult<RequestView>> DeclineAsync(RequestActor actor, Guid requestId, RequestDecline input, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(actor);
        ArgumentNullException.ThrowIfNull(input);
        if (!actor.IsAdmin)
            return Fail<RequestView>(StatusCodes.Status403Forbidden, RequestErrors.Forbidden, "Only admins decline requests.");
        var reason = string.IsNullOrWhiteSpace(input.Reason) ? null : input.Reason.Trim();
        if (reason is { Length: > MediaRequest.MaxDeclineReasonLength })
            return Invalid<RequestView>($"The reason has at most {MediaRequest.MaxDeclineReasonLength} characters.");
        MediaRequest request;
        await using (var db = await contexts.CreateDbContextAsync(cancellationToken).ConfigureAwait(false))
        {
            var found = await db.MediaRequests.SingleOrDefaultAsync(r => r.Id == requestId, cancellationToken).ConfigureAwait(false);
            if (found is null)
                return NotFound<RequestView>();
            if (found.Version != input.Version)
                return Conflict<RequestView>();
            if (found.Status is not (MediaRequestStatus.Pending or MediaRequestStatus.Failed))
                return InvalidState<RequestView>("Only pending or failed requests can be declined.");
            found.Status = MediaRequestStatus.Declined;
            found.DecidedByUserId = actor.UserId;
            found.DecidedAt = Now();
            found.DeclineReason = reason;
            try
            {
                await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
            }
            catch (DbUpdateConcurrencyException)
            {
                return Conflict<RequestView>();
            }
            request = found;
        }
        events.Publish(new RequestChangedClientEvent(request.UserId, request.Id, RequestChangedClientEvent.StatusOf(MediaRequestStatus.Declined)));
        return await ViewAsync(actor, requestId, cancellationToken).ConfigureAwait(false);
    }

    public async Task<RequestResult<bool>> CancelAsync(RequestActor actor, Guid requestId, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(actor);
        var current = await ReadAsync(requestId, cancellationToken).ConfigureAwait(false);
        if (current is null || (!actor.IsAdmin && current.UserId != actor.UserId))
            return NotFound<bool>();
        var catalogueId = RequestTitleIds.Of(current);
        var result = await UnderServiceLocksAsync(
            new RequestLockProbeContext(RequestLockOperation.Cancel, current.Kind, catalogueId, requestId),
            (db, ct) => ResolveTargetAsync(db, current, ct),
            service => SendKeys(service, catalogueId),
            async (service, ct) =>
            {
                await using var db = await contexts.CreateDbContextAsync(ct).ConfigureAwait(false);
                var request = await db.MediaRequests.AsNoTracking().SingleOrDefaultAsync(r => r.Id == requestId, ct).ConfigureAwait(false);
                if (request is null)
                    return NotFound<bool>();
                if ((await ResolveTargetAsync(db, request, ct).ConfigureAwait(false))?.ServiceId != service)
                    return null;
                if (!actor.IsAdmin && request.Status is not (MediaRequestStatus.Pending or MediaRequestStatus.Failed))
                    return InvalidState<bool>("You can cancel only pending or failed requests.");
                if (await db.MediaRequests.Where(r => r.Id == requestId && r.Version == request.Version).ExecuteDeleteAsync(ct).ConfigureAwait(false) == 0)
                    return Conflict<bool>();
                return RequestResult<bool>.Ok(true);
            },
            cancellationToken).ConfigureAwait(false);
        if (!result.Value)
            return result;
        events.Publish(new RequestChangedClientEvent(current.UserId, requestId, RequestChangedClientEvent.Cancelled));
        return RequestResult<bool>.Ok(true);
    }

    public async Task<RequestResult<RequestPage>> ListAsync(RequestActor actor, RequestScope scope, MediaRequestStatus? status, int page, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(actor);
        if (scope == RequestScope.All && !actor.IsAdmin)
            return Fail<RequestPage>(StatusCodes.Status403Forbidden, RequestErrors.Forbidden, "Only admins list the requests of every user.");
        if (page < 1 || !Enum.IsDefined(scope) || (status is { } s && !Enum.IsDefined(s)))
            return Invalid<RequestPage>("Unknown scope or status, or page below 1.");
        List<MediaRequest> rows;
        int total;
        await using (var db = await contexts.CreateDbContextAsync(cancellationToken).ConfigureAwait(false))
        {
            var query = db.MediaRequests.AsNoTracking();
            if (scope == RequestScope.Mine)
                query = query.Where(r => r.UserId == actor.UserId);
            if (status is { } filter)
                query = query.Where(r => r.Status == filter);
            total = await query.CountAsync(cancellationToken).ConfigureAwait(false);
            rows = await query.OrderByDescending(r => r.CreatedAt).ThenByDescending(r => r.Id).Skip((page - 1) * PageSize).Take(PageSize)
                .ToListAsync(cancellationToken).ConfigureAwait(false);
        }
        var items = await views.BuildAsync(actor, rows, cancellationToken).ConfigureAwait(false);
        return RequestResult<RequestPage>.Ok(new RequestPage(items, page, total));
    }

    public async Task<RequestResult<RequestView>> GetAsync(RequestActor actor, Guid requestId, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(actor);
        return await ViewAsync(actor, requestId, cancellationToken).ConfigureAwait(false);
    }

    public async Task<RequestResult<RequestOptions>> OptionsAsync(RequestActor actor, DiscoverKind kind, bool is4K, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(actor);
        if (!Enum.IsDefined(kind))
            return Invalid<RequestOptions>("kind is movie or show.");
        var principal = await PrincipalAsync(actor, cancellationToken).ConfigureAwait(false);
        if (principal is null || !RequestRights.MayUseAdvanced(principal))
            return Fail<RequestOptions>(StatusCodes.Status403Forbidden, RequestErrors.AdvancedForbidden, "The request options need the advanced right.");
        return RequestResult<RequestOptions>.Ok(await views.OptionsAsync(kind, is4K, cancellationToken).ConfigureAwait(false));
    }

    /// <summary>The view for the actor: a foreign request is 404 for users that are not admins.</summary>
    private async Task<RequestResult<RequestView>> ViewAsync(RequestActor actor, Guid requestId, CancellationToken cancellationToken)
    {
        var request = await ReadAsync(requestId, cancellationToken).ConfigureAwait(false);
        if (request is null || (!actor.IsAdmin && request.UserId != actor.UserId))
            return NotFound<RequestView>();
        return RequestResult<RequestView>.Ok((await views.BuildAsync(actor, [request], cancellationToken).ConfigureAwait(false))[0]);
    }

    private async Task<MediaRequest?> ReadAsync(Guid requestId, CancellationToken cancellationToken)
    {
        await using var db = await contexts.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        return await db.MediaRequests.AsNoTracking().SingleOrDefaultAsync(r => r.Id == requestId, cancellationToken).ConfigureAwait(false);
    }

    private async Task<RequestPrincipal?> PrincipalAsync(RequestActor actor, CancellationToken cancellationToken)
    {
        await using var db = await contexts.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        var user = await db.Users.AsNoTracking().SingleOrDefaultAsync(u => u.Id == actor.UserId && !u.IsSystem, cancellationToken).ConfigureAwait(false);
        return user is null ? null : RequestPrincipal.Of(user, actor.IsAdmin);
    }

    /// <summary>The requester's view for the watchlist: an admin's, or the library view of the effective role (D138).</summary>
    private async Task<ItemViewer?> ViewerAsync(RequestActor actor, CancellationToken cancellationToken) =>
        actor.IsAdmin ? ItemViewer.Admin(actor.UserId) : await visibility.GetViewerAsync(actor.UserId, allowAdmin: false, cancellationToken).ConfigureAwait(false);

    /// <summary>Remaining units of the kind's quota, <c>null</c> = unlimited; only the requests inside the window are read.</summary>
    private static async Task<int?> RemainingAsync(SnugshelfDbContext db, RequestPrincipal principal, DiscoverKind kind, DateTimeOffset now, CancellationToken cancellationToken)
    {
        var quota = kind == DiscoverKind.Movie ? principal.MovieQuota : principal.ShowQuota;
        if (principal.IsAdmin || quota is null)
            return null;
        var since = now.AddDays(-quota.Days);
        var rows = await db.MediaRequests.AsNoTracking().Where(r => r.UserId == principal.UserId && r.Kind == kind && r.CreatedAt > since)
            .Select(r => new { r.CreatedAt, r.Status, r.Seasons }).ToListAsync(cancellationToken).ConfigureAwait(false);
        return RequestRights.Remaining(principal, kind, rows.Select(r => new QuotaEntry(kind, r.CreatedAt, r.Status, RequestRights.Units(kind, r.Seasons))), now);
    }

    /// <summary>
    /// Scope 6 of the lock protocol: resolves the target's service without a lock, takes <paramref name="keys"/> for it and
    /// runs <paramref name="locked"/>, which re-resolves and answers <c>null</c> (nothing written) when the service moved;
    /// then everything starts over, after <see cref="MaxServiceRounds"/> rounds 409 <c>item.conflict</c>.
    /// </summary>
    private async Task<RequestResult<T>> UnderServiceLocksAsync<T>(
        RequestLockProbeContext context,
        Func<SnugshelfDbContext, CancellationToken, Task<ExternalServiceTarget?>> resolve,
        Func<Guid?, IEnumerable<string>> keys,
        Func<Guid?, CancellationToken, Task<RequestResult<T>?>> locked,
        CancellationToken cancellationToken)
    {
        for (var round = 0; round < MaxServiceRounds; round++)
        {
            Guid? service;
            await using (var db = await contexts.CreateDbContextAsync(cancellationToken).ConfigureAwait(false))
                service = (await resolve(db, cancellationToken).ConfigureAwait(false))?.ServiceId;
            await probe.AfterResolveAsync(context, cancellationToken).ConfigureAwait(false);
            await using (await locks.AcquireAllAsync(keys(service), cancellationToken).ConfigureAwait(false))
            {
                if (await locked(service, cancellationToken).ConfigureAwait(false) is { } result)
                    return result;
            }
            LogStartOver(logger, context.Operation, context.CatalogueId.ToString());
        }
        return Fail<T>(StatusCodes.Status409Conflict, ArrErrors.VersionConflict, "The request target moved to another service meanwhile. Try again.");
    }

    private static string[] SendKeys(Guid? service, CatalogueId catalogueId) =>
        service is { } id ? [JobLockKeys.RequestSend(id, catalogueId)] : [];

    /// <summary>The target a create names, or the default of kind and quality.</summary>
    private static Task<ExternalServiceTarget?> CreateTargetAsync(SnugshelfDbContext db, RequestCreate input, DiscoverKind kind, CancellationToken cancellationToken) =>
        input.TargetId is { } chosen
            ? db.ExternalServiceTargets.AsNoTracking().SingleOrDefaultAsync(t => t.Id == chosen, cancellationToken)
            : DefaultTargetAsync(db, kind, input.Is4K, cancellationToken);

    /// <summary>The target an approve sends to: the one the decision names, else <see cref="ResolveTargetAsync"/>.</summary>
    private static Task<ExternalServiceTarget?> DecisionTargetAsync(SnugshelfDbContext db, MediaRequest request, Guid? chosen, CancellationToken cancellationToken) =>
        chosen is { } id
            ? db.ExternalServiceTargets.AsNoTracking().SingleOrDefaultAsync(t => t.Id == id, cancellationToken)
            : ResolveTargetAsync(db, request, cancellationToken);

    /// <summary>The request target a send uses: the stored one, or after its deletion the default of kind and quality.</summary>
    private static async Task<ExternalServiceTarget?> ResolveTargetAsync(SnugshelfDbContext db, MediaRequest request, CancellationToken cancellationToken)
    {
        if (request.TargetId is { } id
            && await db.ExternalServiceTargets.AsNoTracking().SingleOrDefaultAsync(t => t.Id == id, cancellationToken).ConfigureAwait(false) is { } stored)
            return stored;
        return await DefaultTargetAsync(db, request.Kind, request.Is4K, cancellationToken).ConfigureAwait(false);
    }

    private static Task<ExternalServiceTarget?> DefaultTargetAsync(SnugshelfDbContext db, DiscoverKind kind, bool is4K, CancellationToken cancellationToken)
    {
        var (contentKind, quality) = (RequestTargetKeys.ContentKindOf(kind), RequestTargetKeys.QualityOf(is4K));
        return db.ExternalServiceTargets.AsNoTracking().FirstOrDefaultAsync(t => t.ContentKind == contentKind && t.Quality == quality && t.IsDefault, cancellationToken);
    }

    /// <summary>
    /// A shared instance (D145) that holds the title in 4K through a sent or available 4K request, or as a held 4K entry
    /// (D148): a standard request there would only monitor the 4K entry again, so it counts as available (D146).
    /// </summary>
    private static async Task<bool> HeldIn4KAsync(
        SnugshelfDbContext db, DiscoverKind kind, CatalogueId catalogueId, Guid instanceId, IReadOnlyCollection<HeldTitle> held, CancellationToken cancellationToken) =>
        held.Any(h => h.Is4K && h.InstanceId == instanceId)
        || await db.MediaRequests.WhereTitle(kind, catalogueId).AnyAsync(r => r.Is4K && r.ServiceId == instanceId
            && (r.Status == MediaRequestStatus.Sent || r.Status == MediaRequestStatus.Available), cancellationToken).ConfigureAwait(false);

    private async Task<bool> HeldIn4KAsync(SnugshelfDbContext db, MediaRequest request, Guid instanceId, CancellationToken cancellationToken)
    {
        var catalogueId = RequestTitleIds.Of(request);
        var held = await HeldAsync(db, request.Kind, catalogueId, request.AlternateIds, cancellationToken).ConfigureAwait(false);
        return await HeldIn4KAsync(db, request.Kind, catalogueId, instanceId, held, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>The held titles (D148) of one title, by its catalogue id or one of its alternate ids (tvdb).</summary>
    private async Task<List<HeldTitle>> HeldAsync(
        SnugshelfDbContext db, DiscoverKind kind, CatalogueId catalogueId, IReadOnlyDictionary<string, string>? alternateIds, CancellationToken cancellationToken) =>
        await ArrLibraryQueries.HeldForTitleAsync(db, kind, RequestTitleIds.HoldingIdsOf(catalogueId, alternateIds), time.GetUtcNow(), cancellationToken).ConfigureAwait(false);

    private static Dictionary<int, List<int>> AiredOf(DiscoverTitle title, IEnumerable<int> seasons) =>
        seasons.ToDictionary(s => s, s => title.Seasons.FirstOrDefault(t => t.Number == s)?.AiredEpisodes?.Distinct().Order().ToList() ?? []);

    private static string? OverridesInvalid(int? qualityProfileId, string? rootFolderPath, IReadOnlyList<int>? tags)
    {
        if (qualityProfileId is <= 0)
            return "qualityProfileId must be positive.";
        if (rootFolderPath is not null && (string.IsNullOrWhiteSpace(rootFolderPath) || rootFolderPath.Length > MaxRootFolderLength))
            return $"rootFolderPath needs 1 to {MaxRootFolderLength} characters.";
        if (tags is not null && (tags.Count > MaxTags || tags.Any(t => t <= 0)))
            return $"tags lists at most {MaxTags} positive tag ids.";
        return null;
    }

    private static string KindName(DiscoverKind kind) => kind == DiscoverKind.Movie ? "movies" : "shows";

    private DateTimeOffset Now() => SnugshelfDbContext.TruncateToMicroseconds(time.GetUtcNow());

    private static RequestResult<T> Fail<T>(int status, string code, string message) => RequestResult<T>.Fail(status, code, message);

    private static RequestResult<T> Invalid<T>(string message) => Fail<T>(StatusCodes.Status400BadRequest, RequestCodes.BadRequest, message);

    private static RequestResult<T> NotFound<T>() => Fail<T>(StatusCodes.Status404NotFound, RequestErrors.NotFound, "Request not found.");

    private static RequestResult<T> Conflict<T>() =>
        Fail<T>(StatusCodes.Status409Conflict, ArrErrors.VersionConflict, "The request changed meanwhile. Reload it and try again.");

    private static RequestResult<T> InvalidState<T>(string message) => Fail<T>(StatusCodes.Status409Conflict, RequestErrors.InvalidState, message);

    private static RequestResult<T> Duplicate<T>() =>
        Fail<T>(StatusCodes.Status409Conflict, RequestErrors.Duplicate, "This title is already requested in this quality.");

    private static RequestResult<T> AlreadyAvailable<T>() =>
        Fail<T>(StatusCodes.Status409Conflict, RequestErrors.AlreadyAvailable, "This title is already available in this quality.");

    private static RequestResult<T> NoTarget<T>(bool is4K) =>
        Fail<T>(StatusCodes.Status409Conflict, RequestErrors.NoTarget, $"There is no default request target for {(is4K ? "4K" : "standard")} quality.");

    [LoggerMessage(Level = LogLevel.Information, Message = "Request {RequestId}: sending failed ({Code})")]
    private static partial void LogSendFailed(ILogger logger, Guid requestId, string code);

    [LoggerMessage(Level = LogLevel.Information, Message = "Request {RequestId}: the request target moved to another service under the send lock, the request stays Approved")]
    private static partial void LogServiceMoved(ILogger logger, Guid requestId);

    [LoggerMessage(Level = LogLevel.Information, Message = "Request {Operation} of {CatalogueId}: the request target moved to another service under the lock, starting over")]
    private static partial void LogStartOver(ILogger logger, RequestLockOperation operation, string catalogueId);
}

/// <summary>Generic HTTP codes of the host that the request flow answers with (<c>ProblemCodes</c> lives in the host).</summary>
internal static class RequestCodes
{
    public const string BadRequest = "request.invalid";
}
