using System.Text.Json;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Snugshelf.Addons.Abstractions.Requests;
using Snugshelf.Addons.Abstractions.Services;
using Snugshelf.Core.Catalogue;
using Snugshelf.Core.Data;
using Snugshelf.Core.Entities;
using Snugshelf.Core.Events;
using Snugshelf.Core.Items;
using Snugshelf.Core.Notices;
using Snugshelf.Core.Problems;
using Snugshelf.Core.Requests;
using Snugshelf.Data;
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
    RequestBackendStates backendStates,
    HeldTitles heldTitles,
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

    public const int MaxServiceRounds = 3;

    // The host's guard answers a failing addon call with its own code (AddonErrors in the host), never to be prefixed.
    private const string GuardFailedCode = "addon.handler_failed";

    public async Task<RequestResult<RequestView>> CreateAsync(RequestActor actor, RequestCreate input, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(actor);
        ArgumentNullException.ThrowIfNull(input);
        if (!Enum.IsDefined(input.Kind) || string.IsNullOrWhiteSpace(input.CatalogueId))
            return Invalid<RequestView>("kind is movie or show and catalogueId is required.", ProblemText.Of("problems.request.invalid.requests_title_required"));
        if (!CatalogueId.TryParse(input.CatalogueId.Trim(), out var catalogueId))
            return Fail<RequestView>(StatusCodes.Status400BadRequest, CatalogueErrors.IdInvalid, "catalogueId is <provider>:<key>.");
        if (input.Kind == DiscoverKind.Movie && input.Seasons is not null)
            return MovieSeasons<RequestView>();

        var principal = await PrincipalAsync(actor, cancellationToken).ConfigureAwait(false);
        if (principal is null || !RequestRights.MayRequest(principal, input.Is4K))
            return Forbidden<RequestView>(input.Is4K);
        var advanced = input.TargetId is not null || input.QualityProfileId is not null || input.RootFolderPath is not null || input.Tags is not null;
        if (advanced && !RequestRights.MayUseAdvanced(principal))
            return Fail<RequestView>(StatusCodes.Status403Forbidden, RequestErrors.AdvancedForbidden, "Choosing the request target, profile, root folder or tags needs the advanced right.");

        var found = await titles.GetTitleAsync(input.Kind, catalogueId, input.Kind == DiscoverKind.Show, cancellationToken).ConfigureAwait(false);
        if (found.Value is not { } title)
            return TitleFailed<RequestView>(found);
        var state = await backendStates.TakeStateAsync(cancellationToken).ConfigureAwait(false);
        if (!state.AnyActive)
            return NoBackend<RequestView>();
        if (!state.Requestable.IsRequestable(title.Kind, title.CatalogueId))
            return Fail<RequestView>(StatusCodes.Status409Conflict, RequestErrors.NoTarget, "No request backend serves titles of this catalogue provider and kind.",
                ProblemText.Of("problems.media_request.no_target.catalogue"));
        IReadOnlyList<int>? asked = null;
        if (title.Kind == DiscoverKind.Show)
        {
            asked = RequestSeasons.Normalize(input.Seasons, [.. title.Seasons.Select(s => s.Number)]);
            if (asked is null)
                return SeasonInvalid<RequestView>();
        }

        var result = await UnderServiceLocksAsync(
            new RequestLockProbeContext(RequestLockOperation.Create, title.Kind, title.CatalogueId, null),
            (db, ct) => CreateTargetAsync(db, state, input, title.Kind, title.CatalogueId, ct),
            service => [JobLockKeys.MediaRequestUser(actor.UserId), JobLockKeys.RequestTitle(title.Kind, title.CatalogueId), .. SendKeys(service, title.CatalogueId)],
            (service, ct) => CreateLockedAsync(actor, input, title, asked, state, service, ct),
            cancellationToken).ConfigureAwait(false);
        if (result.Value is not { } created)
            return RequestResult<RequestView>.FailFrom(result);

        if (created.Status == MediaRequestStatus.Pending)
            events.Publish(new RequestChangedClientEvent(actor.UserId, created.Id, RequestChangedClientEvent.StatusOf(MediaRequestStatus.Pending)));
        if (await ViewerAsync(actor, cancellationToken).ConfigureAwait(false) is { } viewer)
            await watchlist.AddAsync(viewer, title, cancellationToken).ConfigureAwait(false);
        if (created.Status == MediaRequestStatus.Approved)
            return (await SendWithLockAsync(state, created.Id, title.Kind, title.CatalogueId, created.Version, title.IsAnime, actor, cancellationToken).ConfigureAwait(false)).View!;
        return await ViewAsync(actor, created.Id, cancellationToken).ConfigureAwait(false);
    }

    private sealed record Created(Guid Id, MediaRequestStatus Status, long Version);

    /// <summary>
    /// Steps 1, 4, 5 and 6 under the create locks: request target (re-resolved; <c>null</c> when its service is not
    /// <paramref name="lockedService"/>), rights, the target's backend (active, serving the title, its required alternate
    /// ids, the overrides it validates), duplicates and presence, quota, insert.
    /// </summary>
    private async Task<RequestResult<Created>?> CreateLockedAsync(
        RequestActor actor, RequestCreate input, DiscoverTitle title, IReadOnlyList<int>? asked, RequestBackendState state, Guid? lockedService,
        CancellationToken cancellationToken)
    {
        await using var db = await contexts.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        var target = await CreateTargetAsync(db, state, input, title.Kind, title.CatalogueId, cancellationToken).ConfigureAwait(false);
        if (target?.ServiceId != lockedService)
            return null;
        var user = await db.Users.AsNoTracking().SingleOrDefaultAsync(u => u.Id == actor.UserId && !u.IsSystem, cancellationToken).ConfigureAwait(false);
        var principal = user is null ? null : RequestPrincipal.Of(user, actor.IsAdmin);
        if (principal is null || !RequestRights.MayRequest(principal, input.Is4K))
            return Fail<Created>(StatusCodes.Status403Forbidden, RequestErrors.Forbidden, "You may not request titles.",
                input.Is4K ? ProblemText.Of("problems.media_request.forbidden.uhd") : null);

        if (input.TargetId is not null && (target is null || !RequestTargetKeys.Fits(target, title.Kind, input.Is4K)))
            return TargetInvalid<Created>();
        if (target is null)
            return NoTarget<Created>(input.Is4K);
        if (state.ForService(target.ServiceId) is not { } backend)
            return NoBackend<Created>();
        var contentKind = RequestTargetKeys.ContentKindOf(title.Kind);
        if (!backend.Serves(contentKind, title.CatalogueId.Provider))
            return TargetInvalid<Created>();
        if (backend.MissingAlternate(contentKind, title.AlternateIds) is { } missing)
            return Fail<Created>(StatusCodes.Status409Conflict, RequestErrors.NoTvdb, $"The title has no {missing} id, the request backend cannot add it.");
        var packed = Overrides(backend, new RequestAdvancedFields { QualityProfileId = input.QualityProfileId, RootFolderPath = input.RootFolderPath, Tags = input.Tags });
        if (packed.Error is { } overridesError)
            return RequestResult<Created>.FailFrom(overridesError);
        var held = await heldTitles.HeldForTitleAsync(db, state, title.Kind, title.CatalogueId, title.AlternateIds, cancellationToken).ConfigureAwait(false);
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
                    ? Fail<Created>(StatusCodes.Status409Conflict, code, "Every season is already requested in this quality.",
                        ProblemText.Of("problems.media_request.duplicate.seasons"))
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
                $"The {(title.Kind == DiscoverKind.Movie ? "movie" : "show")} quota leaves {remaining}.",
                title.Kind == DiscoverKind.Movie
                    ? ProblemText.Of("problems.media_request.quota_exceeded.movies")
                    : ProblemText.Of("problems.media_request.quota_exceeded.seasons", ("count", Math.Max(0, remaining))));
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
            TargetSettings = packed.Column,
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
            return AdminOnly<RequestView>("Only admins approve requests.");
        var current = await ReadAsync(requestId, cancellationToken).ConfigureAwait(false);
        if (current is null)
            return NotFound<RequestView>();
        if (IsDataDeleted(current))
            return DataDeleted<RequestView>();
        if (current.Kind == DiscoverKind.Movie && input.Seasons is not null)
            return MovieSeasons<RequestView>();

        DiscoverTitle? title = null;
        if (current.Kind == DiscoverKind.Show)
        {
            var found = await titles.GetTitleAsync(DiscoverKind.Show, RequestTitleIds.Of(current), input.Seasons is not null, cancellationToken).ConfigureAwait(false);
            // Without a catalogue provider an approval without a season change goes on from the stored request (D169 (5)).
            if (found.Value is null && !(found.Code == CatalogueErrors.FeatureUnavailable && input.Seasons is null))
                return TitleFailed<RequestView>(found);
            title = found.Value;
        }
        IReadOnlyList<int>? seasons = null;
        if (input.Seasons is not null)
        {
            seasons = RequestSeasons.Normalize(input.Seasons, [.. title!.Seasons.Select(s => s.Number)]);
            if (seasons is null)
                return SeasonInvalid<RequestView>();
        }

        var catalogueId = RequestTitleIds.Of(current);
        var seasonsChange = seasons is not null && !seasons.SequenceEqual(current.Seasons ?? []);
        var state = await backendStates.TakeStateAsync(cancellationToken).ConfigureAwait(false);
        var result = await UnderServiceLocksAsync(
            new RequestLockProbeContext(RequestLockOperation.Approve, current.Kind, catalogueId, requestId),
            (db, ct) => DecisionTargetAsync(db, state, current, input.TargetId, ct),
            service => [.. seasonsChange ? [JobLockKeys.RequestTitle(current.Kind, catalogueId)] : Array.Empty<string>(), .. SendKeys(service, catalogueId)],
            async (service, ct) =>
            {
                var approved = await ApproveLockedAsync(actor, requestId, input, title, seasons, state, service, ct).ConfigureAwait(false);
                if (approved is null)
                    return null;
                if (approved.Value is not { } version)
                    return RequestResult<Decided>.FailFrom(approved);
                var outcome = await SendLockedAsync(state, requestId, version, title?.IsAnime ?? false, service, ct).ConfigureAwait(false);
                return RequestResult<Decided>.Ok(new Decided(outcome, await ViewAsync(actor, requestId, ct).ConfigureAwait(false)));
            },
            cancellationToken).ConfigureAwait(false);
        return await PublishAsync(result, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// Approve under the send lock of <paramref name="lockedService"/>: <c>Pending|Failed -> Approved</c> with the version
    /// check, committed before sending; <c>null</c> (nothing written) when the decision's target is on another service; 409
    /// <c>feature.unavailable</c> (nothing written) when the request's service is not active (decision 10).
    /// </summary>
    private async Task<RequestResult<long?>?> ApproveLockedAsync(
        RequestActor actor, Guid requestId, RequestDecision input, DiscoverTitle? title, IReadOnlyList<int>? seasons, RequestBackendState state,
        Guid? lockedService, CancellationToken cancellationToken)
    {
        await using var db = await contexts.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        var request = await db.MediaRequests.SingleOrDefaultAsync(r => r.Id == requestId, cancellationToken).ConfigureAwait(false);
        if (request is null)
            return NotFound<long?>();
        if (IsDataDeleted(request))
            return DataDeleted<long?>();
        if (request.Version != input.Version)
            return Conflict<long?>();
        if (request.Status is not (MediaRequestStatus.Pending or MediaRequestStatus.Failed))
            return InvalidState<long?>("Only pending or failed requests can be approved.", ProblemText.Of("problems.media_request.invalid_state.approve"));
        var resolved = await DecisionTargetAsync(db, state, request, input.TargetId, cancellationToken).ConfigureAwait(false);
        if (resolved?.ServiceId != lockedService)
            return null;
        if (ServiceInactive(state, request, resolved))
            return NoBackend<long?>();

        var overrides = RequestAdvancedFields.Parse(request.TargetSettings) ?? new RequestAdvancedFields();
        if (input.TargetId is { } chosen)
        {
            if (resolved is null || !RequestTargetKeys.Fits(resolved, request.Kind, request.Is4K)
                || !state.Serves(resolved.ServiceId, RequestTargetKeys.ContentKindOf(request.Kind), request.CatalogueProvider))
                return TargetInvalid<long?>();
            if (request.TargetId != chosen)
                overrides = new RequestAdvancedFields();
            request.TargetId = chosen;
        }
        else if (request.TargetId is null)
        {
            // The chosen request target is gone: its overrides go with it (fallback to the default).
            overrides = new RequestAdvancedFields();
        }
        var adminOverrides = input.QualityProfileId is not null || input.RootFolderPath is not null || input.Tags is not null;
        overrides = overrides with
        {
            QualityProfileId = input.QualityProfileId ?? overrides.QualityProfileId,
            RootFolderPath = input.RootFolderPath ?? overrides.RootFolderPath,
            Tags = input.Tags ?? overrides.Tags,
        };
        if (resolved is null)
            return NoTarget<long?>(request.Is4K);
        var packed = Overrides(state.ForService(resolved.ServiceId)!, overrides);
        if (packed.Error is { } overridesError)
            return RequestResult<long?>.FailFrom(overridesError);
        request.TargetSettings = packed.Column;
        if (request.TargetId is null && adminOverrides)
            request.TargetId = resolved.Id;
        if (!request.Is4K && await HeldIn4KAsync(db, state, request, resolved.ServiceId, cancellationToken).ConfigureAwait(false))
            return AlreadyAvailable<long?>();

        var now = Now();
        if (seasons is not null && !seasons.SequenceEqual(request.Seasons ?? []))
        {
            var others = await db.MediaRequests.AsNoTracking().WhereOpen()
                .WhereTitle(request.Kind, RequestTitleIds.Of(request)).Where(r => r.Id != request.Id && r.Is4K == request.Is4K)
                .Select(r => r.Seasons).ToListAsync(cancellationToken).ConfigureAwait(false);
            if (others.SelectMany(s => s ?? []).Intersect(seasons).Any())
                return Fail<long?>(StatusCodes.Status409Conflict, RequestErrors.Duplicate, "Another open request already holds one of these seasons in this quality.",
                    ProblemText.Of("problems.media_request.duplicate.other_request"));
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
            return AdminOnly<RequestView>("Only admins retry requests.");
        var current = await ReadAsync(requestId, cancellationToken).ConfigureAwait(false);
        if (current is null)
            return NotFound<RequestView>();
        if (IsDataDeleted(current))
            return DataDeleted<RequestView>();
        if (current.Status != MediaRequestStatus.Failed)
            return InvalidState<RequestView>("Only failed requests can be retried.", ProblemText.Of("problems.media_request.invalid_state.retry"));
        var anime = false;
        if (current.Kind == DiscoverKind.Show)
        {
            var found = await titles.GetTitleAsync(DiscoverKind.Show, RequestTitleIds.Of(current), false, cancellationToken).ConfigureAwait(false);
            // Without a catalogue provider the retry goes on from the stored request, the anime rule unknown (D169 (5)).
            if (found.Value is null && found.Code != CatalogueErrors.FeatureUnavailable)
                return TitleFailed<RequestView>(found);
            anime = found.Value?.IsAnime ?? false;
        }

        var catalogueId = RequestTitleIds.Of(current);
        var state = await backendStates.TakeStateAsync(cancellationToken).ConfigureAwait(false);
        var result = await UnderServiceLocksAsync(
            new RequestLockProbeContext(RequestLockOperation.Retry, current.Kind, catalogueId, requestId),
            (db, ct) => ResolveTargetAsync(db, state, current, ct),
            service => SendKeys(service, catalogueId),
            async (service, ct) =>
            {
                var retried = await RetryLockedAsync(state, requestId, current.Version, service, ct).ConfigureAwait(false);
                if (retried is null)
                    return null;
                if (retried.Value is not { } version)
                    return RequestResult<Decided>.FailFrom(retried);
                var outcome = await SendLockedAsync(state, requestId, version, anime, service, ct).ConfigureAwait(false);
                return RequestResult<Decided>.Ok(new Decided(outcome, await ViewAsync(actor, requestId, ct).ConfigureAwait(false)));
            },
            cancellationToken).ConfigureAwait(false);
        return await PublishAsync(result, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// The retry's write under the send lock of <paramref name="lockedService"/>: <c>Failed -> Approved</c>, committed before
    /// sending; <c>null</c> (nothing written) when the request's target is on another service; 409 <c>feature.unavailable</c>
    /// (nothing written) when the request's service is not active.
    /// </summary>
    private async Task<RequestResult<long?>?> RetryLockedAsync(
        RequestBackendState state, Guid requestId, long readVersion, Guid? lockedService, CancellationToken cancellationToken)
    {
        await using var db = await contexts.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        var request = await db.MediaRequests.SingleOrDefaultAsync(r => r.Id == requestId, cancellationToken).ConfigureAwait(false);
        if (request is null)
            return NotFound<long?>();
        if (IsDataDeleted(request))
            return DataDeleted<long?>();
        if (request.Status != MediaRequestStatus.Failed)
            return request.Version == readVersion
                ? InvalidState<long?>("Only failed requests can be retried.", ProblemText.Of("problems.media_request.invalid_state.retry"))
                : Conflict<long?>();
        var resolved = await ResolveTargetAsync(db, state, request, cancellationToken).ConfigureAwait(false);
        if (resolved?.ServiceId != lockedService)
            return null;
        if (ServiceInactive(state, request, resolved))
            return NoBackend<long?>();
        if (resolved is null)
            return NoTarget<long?>(request.Is4K);
        if (!request.Is4K && await HeldIn4KAsync(db, state, request, resolved.ServiceId, cancellationToken).ConfigureAwait(false))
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
        var state = await backendStates.TakeStateAsync(cancellationToken).ConfigureAwait(false);
        return (await SendWithLockAsync(state, requestId, current.Kind, RequestTitleIds.Of(current), current.Version, anime, null, cancellationToken)
            .ConfigureAwait(false)).Status;
    }

    /// <summary>
    /// The resend branch: the send lock of the resolved service (none without a target), the send of the version the
    /// caller read, the view for <paramref name="viewer"/> still under the lock (a cancel waiting for the lock cannot remove
    /// the row before), then the event.
    /// </summary>
    private async Task<(MediaRequestStatus? Status, RequestResult<RequestView>? View)> SendWithLockAsync(
        RequestBackendState state, Guid requestId, DiscoverKind kind, CatalogueId catalogueId, long version, bool anime, RequestActor? viewer,
        CancellationToken cancellationToken)
    {
        SendOutcome outcome;
        RequestResult<RequestView>? view = null;
        Guid? service;
        await using (var db = await contexts.CreateDbContextAsync(cancellationToken).ConfigureAwait(false))
        {
            var request = await db.MediaRequests.AsNoTracking().SingleOrDefaultAsync(r => r.Id == requestId, cancellationToken).ConfigureAwait(false);
            service = request is null ? null : (await ResolveTargetAsync(db, state, request, cancellationToken).ConfigureAwait(false))?.ServiceId;
        }
        await probe.AfterResolveAsync(new RequestLockProbeContext(RequestLockOperation.Send, kind, catalogueId, requestId), cancellationToken).ConfigureAwait(false);
        await using (await locks.AcquireAllAsync(SendKeys(service, catalogueId), cancellationToken).ConfigureAwait(false))
        {
            outcome = await SendLockedAsync(state, requestId, version, anime, service, cancellationToken).ConfigureAwait(false);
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
    /// an <c>Approved</c> row with <paramref name="version"/> whose target is still on that service is sent through the
    /// service's request backend, outside any transaction, then updated on the same condition. A target on another service
    /// or a service that is not active leaves the row <c>Approved</c>.
    /// </summary>
    private async Task<SendOutcome> SendLockedAsync(
        RequestBackendState state, Guid requestId, long version, bool anime, Guid? lockedService, CancellationToken cancellationToken)
    {
        MediaRequest? request;
        ExternalServiceTarget? target;
        string userName;
        await using (var db = await contexts.CreateDbContextAsync(cancellationToken).ConfigureAwait(false))
        {
            request = await db.MediaRequests.AsNoTracking().SingleOrDefaultAsync(r => r.Id == requestId, cancellationToken).ConfigureAwait(false);
            if (request is null || request.Status != MediaRequestStatus.Approved || request.Version != version)
                return new SendOutcome(request?.Status, null, null);
            target = await ResolveTargetAsync(db, state, request, cancellationToken).ConfigureAwait(false);
            if (target is not null && target.ServiceId != lockedService)
            {
                LogServiceMoved(logger, requestId);
                return new SendOutcome(MediaRequestStatus.Approved, null, null);
            }
            if (ServiceInactive(state, request, target))
            {
                LogServiceInactive(logger, requestId);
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
            var backend = state.ForService(target.ServiceId)!;
            var outcome = await backend.Backend.SendAsync(SendContext(request, target, backend.Services[target.ServiceId], userName, anime), cancellationToken)
                .ConfigureAwait(false);
            result = outcome.Success
                ? RequestSendResult.Sent(target.ServiceId, outcome.EntryKey!)
                : RequestSendResult.Failed(outcome.Code!, outcome.Message ?? string.Empty);
        }

        var now = Now();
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
                    u.SetProperty(r => r.ServiceId, result.ServiceId);
                    u.SetProperty(r => r.ExternalEntryKey, result.EntryKey);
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

    /// <summary>
    /// What the backend gets (decision 7): the stored title ids, the seasons with their aired episodes, the target's settings
    /// and the request's overrides (already <c>null</c> after a fallback to the default target).
    /// </summary>
    private static RequestSendContext SendContext(MediaRequest request, ExternalServiceTarget target, ServiceRecord service, string userName, bool anime) => new()
    {
        RequestId = request.Id,
        ContentKind = RequestTargetKeys.ContentKindOf(request.Kind),
        CatalogueProviderId = request.CatalogueProvider,
        CatalogueKey = request.CatalogueKey,
        AlternateIds = request.AlternateIds ?? new Dictionary<string, string>(),
        Seasons = request.Seasons?.Select(n => new RequestSendSeason(n, request.AiredEpisodes?.GetValueOrDefault(n) ?? [])).ToList(),
        Quality = RequestTargetKeys.QualityOf(request.Is4K),
        Service = service,
        TargetSettingsJson = target.Settings,
        OverridesJson = request.TargetSettings,
        IsAnime = anime,
        UserId = request.UserId,
        UserName = userName,
    };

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
            return RequestResult<RequestView>.FailFrom(result);
        await PublishAsync(decided.Outcome, cancellationToken).ConfigureAwait(false);
        return decided.View;
    }

    public async Task<RequestResult<RequestView>> DeclineAsync(RequestActor actor, Guid requestId, RequestDecline input, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(actor);
        ArgumentNullException.ThrowIfNull(input);
        if (!actor.IsAdmin)
            return AdminOnly<RequestView>("Only admins decline requests.");
        var reason = string.IsNullOrWhiteSpace(input.Reason) ? null : input.Reason.Trim();
        if (reason is { Length: > MediaRequest.MaxDeclineReasonLength })
            return Invalid<RequestView>($"The reason has at most {MediaRequest.MaxDeclineReasonLength} characters.",
                ProblemText.Of("problems.request.invalid.requests_decline_reason", ("max", MediaRequest.MaxDeclineReasonLength)));
        MediaRequest request;
        await using (var db = await contexts.CreateDbContextAsync(cancellationToken).ConfigureAwait(false))
        {
            var found = await db.MediaRequests.SingleOrDefaultAsync(r => r.Id == requestId, cancellationToken).ConfigureAwait(false);
            if (found is null)
                return NotFound<RequestView>();
            if (found.Version != input.Version)
                return Conflict<RequestView>();
            if (found.Status is not (MediaRequestStatus.Pending or MediaRequestStatus.Failed))
                return InvalidState<RequestView>("Only pending or failed requests can be declined.", ProblemText.Of("problems.media_request.invalid_state.decline"));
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
        var state = await backendStates.TakeStateAsync(cancellationToken).ConfigureAwait(false);
        var result = await UnderServiceLocksAsync(
            new RequestLockProbeContext(RequestLockOperation.Cancel, current.Kind, catalogueId, requestId),
            (db, ct) => ResolveTargetAsync(db, state, current, ct),
            service => SendKeys(service, catalogueId),
            async (service, ct) =>
            {
                await using var db = await contexts.CreateDbContextAsync(ct).ConfigureAwait(false);
                var request = await db.MediaRequests.AsNoTracking().SingleOrDefaultAsync(r => r.Id == requestId, ct).ConfigureAwait(false);
                if (request is null)
                    return NotFound<bool>();
                if ((await ResolveTargetAsync(db, state, request, ct).ConfigureAwait(false))?.ServiceId != service)
                    return null;
                if (!actor.IsAdmin && request.Status is not (MediaRequestStatus.Pending or MediaRequestStatus.Failed))
                    return InvalidState<bool>("You can cancel only pending or failed requests.", ProblemText.Of("problems.media_request.invalid_state.withdraw"));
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
            return AdminOnly<RequestPage>("Only admins list the requests of every user.");
        if (page < 1 || !Enum.IsDefined(scope) || (status is { } s && !Enum.IsDefined(s)))
            return Invalid<RequestPage>("Unknown scope or status, or page below 1.", ProblemText.Of("problems.request.invalid.requests_list"));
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
            return Invalid<RequestOptions>("kind is movie or show.", ProblemText.Of("problems.request.invalid.requests_kind"));
        var principal = await PrincipalAsync(actor, cancellationToken).ConfigureAwait(false);
        if (principal is null || !RequestRights.MayUseAdvanced(principal))
            return Fail<RequestOptions>(StatusCodes.Status403Forbidden, RequestErrors.AdvancedForbidden, "The request options need the advanced right.");
        var state = await backendStates.TakeStateAsync(cancellationToken).ConfigureAwait(false);
        return RequestResult<RequestOptions>.Ok(await views.OptionsAsync(state, kind, is4K, cancellationToken).ConfigureAwait(false));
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
        return Fail<T>(StatusCodes.Status409Conflict, RequestErrors.VersionConflict, "The request target moved to another service meanwhile. Try again.",
            ProblemText.Of("problems.item.conflict.requests_target_moved"));
    }

    private static string[] SendKeys(Guid? service, CatalogueId catalogueId) =>
        service is { } id ? [JobLockKeys.RequestSend(id, catalogueId)] : [];

    /// <summary>The target a create names, or the default of kind and quality among the active backends serving the title.</summary>
    private static Task<ExternalServiceTarget?> CreateTargetAsync(
        SnugshelfDbContext db, RequestBackendState state, RequestCreate input, DiscoverKind kind, CatalogueId catalogueId, CancellationToken cancellationToken) =>
        input.TargetId is { } chosen
            ? db.ExternalServiceTargets.AsNoTracking().SingleOrDefaultAsync(t => t.Id == chosen, cancellationToken)
            : DefaultTargetAsync(db, state, kind, catalogueId.Provider, input.Is4K, cancellationToken);

    /// <summary>The target an approve sends to: the one the decision names, else <see cref="ResolveTargetAsync"/>.</summary>
    private static Task<ExternalServiceTarget?> DecisionTargetAsync(
        SnugshelfDbContext db, RequestBackendState state, MediaRequest request, Guid? chosen, CancellationToken cancellationToken) =>
        chosen is { } id
            ? db.ExternalServiceTargets.AsNoTracking().SingleOrDefaultAsync(t => t.Id == id, cancellationToken)
            : ResolveTargetAsync(db, state, request, cancellationToken);

    /// <summary>
    /// The request target a send uses: the stored one (whatever its service's state), or after its deletion the default of
    /// kind and quality among the active backends serving the request's title.
    /// </summary>
    private static async Task<ExternalServiceTarget?> ResolveTargetAsync(
        SnugshelfDbContext db, RequestBackendState state, MediaRequest request, CancellationToken cancellationToken)
    {
        if (request.TargetId is { } id
            && await db.ExternalServiceTargets.AsNoTracking().SingleOrDefaultAsync(t => t.Id == id, cancellationToken).ConfigureAwait(false) is { } stored)
            return stored;
        return await DefaultTargetAsync(db, state, request.Kind, request.CatalogueProvider, request.Is4K, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>The default target of kind and quality on a service of an active backend that serves titles of <paramref name="catalogueProvider"/>.</summary>
    private static async Task<ExternalServiceTarget?> DefaultTargetAsync(
        SnugshelfDbContext db, RequestBackendState state, DiscoverKind kind, string catalogueProvider, bool is4K, CancellationToken cancellationToken)
    {
        if (!state.AnyActive)
            return null;
        var (contentKind, quality) = (RequestTargetKeys.ContentKindOf(kind), RequestTargetKeys.QualityOf(is4K));
        var defaults = await db.ExternalServiceTargets.AsNoTracking().Where(t => t.ContentKind == contentKind && t.Quality == quality && t.IsDefault)
            .OrderBy(t => t.Id).ToListAsync(cancellationToken).ConfigureAwait(false);
        return defaults.FirstOrDefault(t => state.Serves(t.ServiceId, contentKind, catalogueProvider));
    }

    /// <summary>
    /// Decision 10: the request's service is not active: the stored <c>ServiceId</c> once sent, or the service of the target
    /// it sends to (explicit or the default resolved among active backends).
    /// </summary>
    private static bool ServiceInactive(RequestBackendState state, MediaRequest request, ExternalServiceTarget? target) =>
        (request.ServiceId is { } stored && state.ForService(stored) is null) || (target is not null && state.ForService(target.ServiceId) is null);

    /// <summary>
    /// Decision 4: the advanced fields packed into one JSON object and validated and normalized by the target's backend; no
    /// field gives a <c>null</c> column without asking it, a normalized empty object too. A backend without advanced options
    /// answers 400 <c>media_request.advanced_unsupported</c>; a refusal is 400 with the backend's code (<see cref="AddonRefusal"/>
    /// for an addon's).
    /// </summary>
    private static (string? Column, RequestResult<bool>? Error) Overrides(ActiveRequestBackend backend, RequestAdvancedFields overrides)
    {
        if (overrides.IsEmpty)
            return (null, null);
        if (!backend.Backend.SupportsAdvancedOptions)
        {
            var text = ProblemText.Of("problems.media_request.advanced_unsupported");
            return (null, Fail<bool>(StatusCodes.Status400BadRequest, RequestErrors.AdvancedUnsupported,
                "The request backend of this request target takes no quality profile, root folder or tags.", text,
                [.. AdvancedFieldNames(overrides).Select(name => new ProblemField(name, text))]));
        }
        var validation = backend.Backend.ValidateOverrides(overrides.Write());
        if (!validation.IsValid)
        {
            if (!backend.Info.BuiltIn && validation.Code != GuardFailedCode)
                return (null, AddonRefusal(backend.Info.AddonId, validation));
            return (null, Fail<bool>(StatusCodes.Status400BadRequest, validation.Code!, validation.Message ?? OverridesRefused));
        }
        return (IsEmptyObject(validation.NormalizedJson!) ? null : validation.NormalizedJson, null);
    }

    private const string OverridesRefused = "The request backend refused the overrides.";

    /// <summary>
    /// An addon's refusal: its code with the addon id in front, and its text <c>problems.&lt;code&gt;[.&lt;variant&gt;]</c> as detail and
    /// at the field, formatted by the host in the request language; without a text the English message.
    /// </summary>
    private static RequestResult<bool> AddonRefusal(string addonId, RequestValidation validation)
    {
        var code = addonId + "." + validation.Code;
        var message = validation.Message ?? OverridesRefused;
        var key = "problems." + validation.Code + (validation.Variant is { } variant ? "." + variant : "");
        var text = new ProblemText(key, validation.Arguments);
        return Fail<bool>(StatusCodes.Status400BadRequest, code, message, text,
            validation.Field is { } field ? [new ProblemField(field, text, code, message)] : null);
    }

    private static bool IsEmptyObject(string json)
    {
        try
        {
            using var document = JsonDocument.Parse(json);
            return document.RootElement.ValueKind == JsonValueKind.Object && !document.RootElement.EnumerateObject().Any();
        }
        catch (JsonException)
        {
            return false;
        }
    }

    /// <summary>
    /// A shared instance (D145) that holds the title in 4K through a sent or available 4K request, or as a held 4K entry
    /// (D148): a standard request there would only monitor the 4K entry again, so it counts as available (D146).
    /// </summary>
    private static async Task<bool> HeldIn4KAsync(
        SnugshelfDbContext db, DiscoverKind kind, CatalogueId catalogueId, Guid instanceId, IReadOnlyCollection<HeldTitle> held, CancellationToken cancellationToken) =>
        held.Any(h => h.Is4K && h.ServiceId == instanceId)
        || await db.MediaRequests.WhereTitle(kind, catalogueId).AnyAsync(r => r.Is4K && r.ServiceId == instanceId
            && (r.Status == MediaRequestStatus.Sent || r.Status == MediaRequestStatus.Available), cancellationToken).ConfigureAwait(false);

    private async Task<bool> HeldIn4KAsync(SnugshelfDbContext db, RequestBackendState state, MediaRequest request, Guid instanceId, CancellationToken cancellationToken)
    {
        var catalogueId = RequestTitleIds.Of(request);
        var held = await heldTitles.HeldForTitleAsync(db, state, request.Kind, catalogueId, request.AlternateIds, cancellationToken).ConfigureAwait(false);
        return await HeldIn4KAsync(db, request.Kind, catalogueId, instanceId, held, cancellationToken).ConfigureAwait(false);
    }

    private static Dictionary<int, List<int>> AiredOf(DiscoverTitle title, IEnumerable<int> seasons) =>
        seasons.ToDictionary(s => s, s => title.Seasons.FirstOrDefault(t => t.Number == s)?.AiredEpisodes?.Distinct().Order().ToList() ?? []);

    private static string KindName(DiscoverKind kind) => kind == DiscoverKind.Movie ? "movies" : "shows";

    private DateTimeOffset Now() => SnugshelfDbContext.TruncateToMicroseconds(time.GetUtcNow());

    private const string SeasonsField = "seasons";

    private static RequestResult<T> Fail<T>(int status, string code, string message) => RequestResult<T>.Fail(status, code, message);

    private static RequestResult<T> Fail<T>(int status, string code, string message, ProblemText? text, IReadOnlyList<ProblemField>? fields = null) =>
        RequestResult<T>.Fail(status, code, message, text, fields);

    private static RequestResult<T> Invalid<T>(string message, ProblemText text, IReadOnlyList<ProblemField>? fields = null) =>
        Fail<T>(StatusCodes.Status400BadRequest, RequestCodes.BadRequest, message, text, fields);

    private static RequestResult<T> MovieSeasons<T>()
    {
        var text = ProblemText.Of("problems.request.invalid.requests_movie_seasons");
        return Invalid<T>("A movie request has no seasons.", text, [new ProblemField(SeasonsField, text)]);
    }

    private static RequestResult<T> SeasonInvalid<T>()
    {
        var text = ProblemText.Of("problems.media_request.season_invalid");
        return Fail<T>(StatusCodes.Status400BadRequest, RequestErrors.SeasonInvalid, "List at least one season that exists at TMDB.", text,
            [new ProblemField(SeasonsField, text)]);
    }

    private static RequestResult<T> Forbidden<T>(bool is4K) =>
        is4K
            ? Fail<T>(StatusCodes.Status403Forbidden, RequestErrors.Forbidden, "You may not request 4K.", ProblemText.Of("problems.media_request.forbidden.uhd"))
            : Fail<T>(StatusCodes.Status403Forbidden, RequestErrors.Forbidden, "You may not request titles.");

    private static RequestResult<T> AdminOnly<T>(string message) =>
        Fail<T>(StatusCodes.Status403Forbidden, RequestErrors.Forbidden, message, ProblemText.Of("problems.media_request.forbidden.admin_only"));

    /// <summary>The catalogue's refusal of the title with the catalogue's own text and fields.</summary>
    private static RequestResult<T> TitleFailed<T>(RequestResult<DiscoverTitle> found) =>
        Fail<T>(found.Status, found.Code ?? RequestErrors.NotFound, found.Message ?? "The title cannot be read.", found.Text, found.Fields);

    /// <summary>The body paths of the advanced fields a request sets (<c>createRequest</c> and <c>approveRequest</c> use the same names).</summary>
    private static IEnumerable<string> AdvancedFieldNames(RequestAdvancedFields overrides)
    {
        if (overrides.QualityProfileId is not null)
            yield return "qualityProfileId";
        if (overrides.RootFolderPath is not null)
            yield return "rootFolderPath";
        if (overrides.Tags is not null)
            yield return "tags";
    }

    private static RequestResult<T> NotFound<T>() => Fail<T>(StatusCodes.Status404NotFound, RequestErrors.NotFound, "Request not found.");

    private static RequestResult<T> Conflict<T>() =>
        Fail<T>(StatusCodes.Status409Conflict, RequestErrors.VersionConflict, "The request changed meanwhile. Reload it and try again.");

    private static RequestResult<T> InvalidState<T>(string message, ProblemText text) =>
        Fail<T>(StatusCodes.Status409Conflict, RequestErrors.InvalidState, message, text);

    private static bool IsDataDeleted(MediaRequest request) =>
        request.Status == MediaRequestStatus.Failed && request.FailureCode == RequestErrors.DataDeleted;

    private static RequestResult<T> DataDeleted<T>() =>
        Fail<T>(StatusCodes.Status409Conflict, RequestErrors.DataDeleted, "The service of this request was deleted with its addon data. Request the title again.");

    private static RequestResult<T> Duplicate<T>() =>
        Fail<T>(StatusCodes.Status409Conflict, RequestErrors.Duplicate, "This title is already requested in this quality.");

    private static RequestResult<T> AlreadyAvailable<T>() =>
        Fail<T>(StatusCodes.Status409Conflict, RequestErrors.AlreadyAvailable, "This title is already available in this quality.");

    private static RequestResult<T> TargetInvalid<T>() =>
        Fail<T>(StatusCodes.Status409Conflict, RequestErrors.TargetInvalid, "The request target does not exist or does not fit kind, quality and title.");

    /// <summary>Decision 10: no active request backend, or the request's service is not active (ADDONS.md 9.2).</summary>
    private static RequestResult<T> NoBackend<T>() =>
        Fail<T>(StatusCodes.Status409Conflict, CatalogueErrors.FeatureUnavailable, "No request backend serves this request now.",
            ProblemText.Of("problems.feature.unavailable.requests_no_backend"));

    private static RequestResult<T> NoTarget<T>(bool is4K) =>
        Fail<T>(StatusCodes.Status409Conflict, RequestErrors.NoTarget, $"There is no default request target for {(is4K ? "4K" : "standard")} quality.",
            is4K ? ProblemText.Of("problems.media_request.no_target.uhd") : ProblemText.Of("problems.media_request.no_target.standard"));

    [LoggerMessage(Level = LogLevel.Information, Message = "Request {RequestId}: sending failed ({Code})")]
    private static partial void LogSendFailed(ILogger logger, Guid requestId, string code);

    [LoggerMessage(Level = LogLevel.Information, Message = "Request {RequestId}: the request target moved to another service under the send lock, the request stays Approved")]
    private static partial void LogServiceMoved(ILogger logger, Guid requestId);

    [LoggerMessage(Level = LogLevel.Information, Message = "Request {RequestId}: the service of the request target is not active, the request stays Approved")]
    private static partial void LogServiceInactive(ILogger logger, Guid requestId);

    [LoggerMessage(Level = LogLevel.Information, Message = "Request {Operation} of {CatalogueId}: the request target moved to another service under the lock, starting over")]
    private static partial void LogStartOver(ILogger logger, RequestLockOperation operation, string catalogueId);
}

/// <summary>Generic HTTP codes of the host that the request flow answers with (<c>ProblemCodes</c> lives in the host).</summary>
internal static class RequestCodes
{
    public const string BadRequest = "request.invalid";
}
