using System.Collections.Concurrent;
using Snugshelf.Core.Configuration;
using Snugshelf.Core.Entities;
using Snugshelf.Core.Events;
using Snugshelf.Core.Playback;
using Snugshelf.Core.Problems;
using Snugshelf.Data;
using Snugshelf.Data.Playback;

namespace Snugshelf.Streaming.Sessions;

/// <summary>
/// Session-Register (D30, D32, D35, D81, D82, Plan <c>m3-sessions</c>). Offene Sessions im Speicher (eine Instanz, D26),
/// beendete mit Grund bis <c>Playback:StreamIdleHours</c> (M-6, nach einem Neustart aus der DB). DB nur über
/// <see cref="PlaybackSessionStore"/>, Aktivität über den Schreibpuffer. Regeln in <see cref="SessionRules"/>, Zustand
/// immer live gerechnet.
/// <list type="bullet">
/// <item>Sperren in fester Reihenfolge: erst die Sperre je User (Starts nacheinander bis nach dem Commit, H-4), dann
/// <c>_gate</c> (synchron, kein DB-Zugriff) für jede Änderung im Speicher und jede Limit-Prüfung (H-2). Ein Start
/// reserviert seinen Platz unter <c>_gate</c> bis nach dem Commit, damit zwei User mit <c>ServerMaxTranscodes=1</c> nicht
/// beide durchkommen.</item>
/// <item>Limits beim Start, beim Ersetzen und beim Übergang ruhend → aktiv (<see cref="Touch"/>, Progress, Prüfung in
/// <see cref="CheckAsync"/>). Eine offene Session desselben Devices zählt beim Start nicht mit (H-3).</item>
/// <item>Events (<see cref="PlaybackSessionChanged"/>, Client-Event <c>session</c>) erst nach dem Commit und außerhalb von
/// <c>_gate</c>, aber noch unter der Sperre je User (M-3).</item>
/// <item>Transitions (<see cref="ISessionTransitions"/>, M6 wave 0d): open with a role and a replacement policy, promote a
/// preloaded session, change the mode of a live session, run slots of shared channel runs. Promotion triggers: the first
/// progress of a preload, the end of the current session by <c>Stopped</c> (own user) or <c>Timeout</c>; an admin stop
/// ends the device's preload <c>Stopped</c>. A preload older than <c>LiveTv:PreloadTimeoutSeconds</c> ends <c>Timeout</c>.</item>
/// </list>
/// </summary>
public sealed class SessionRegistry(
    PlaybackSessionStore store,
    IPlaybackWriteBuffer buffer,
    IEventBus events,
    SnugshelfSettings settings,
    TimeProvider time) : ISessionRegistry, ISessionTransitions
{
    /// <summary>A shared channel run counts as one transcode server-wide and against no user.</summary>
    private static readonly SessionSlot RunSlot = new(Guid.Empty, PlaybackMode.Transcode, PlaybackSessionRole.Normal);

    private readonly Lock _gate = new();
    private readonly Dictionary<Guid, OpenSession> _open = [];
    private readonly ConcurrentDictionary<Guid, EndedSession> _ended = new();
    private readonly ConcurrentDictionary<Guid, SemaphoreSlim> _userLocks = new();
    private readonly ConcurrentDictionary<Guid, UserLimits> _limits = new();
    private readonly List<Reservation> _reserved = [];
    private readonly HashSet<string> _runSlots = new(StringComparer.Ordinal);

    private PlaybackSettings Playback => settings.Playback;

    private TimeSpan IdleLimit => TimeSpan.FromHours(Playback.StreamIdleHours);

    public async Task LoadAsync(CancellationToken cancellationToken)
    {
        var now = time.GetUtcNow();
        var open = await store.LoadOpenAsync(now - IdleLimit, cancellationToken).ConfigureAwait(false);
        var ended = await store.LoadEndedAsync(now - IdleLimit, cancellationToken).ConfigureAwait(false);
        lock (_gate)
        {
            foreach (var session in open)
            {
                var decision = PlaybackJson.ReadDecision(session.Decision) ?? new PlaybackDecision(session.Mode, [], null, null, null, false);
                var loaded = new OpenSession(session.Id, session.UserId, session.DeviceId, session.ItemId, session.MediaVersionId, decision,
                    session.IsRemote, session.PositionTicks, session.StartedAt, session.LastStreamedAt, session.PausedSince, session.Role,
                    session.ChannelId, session.ViewerId);
                _open[session.Id] = loaded with { Reported = StateOf(loaded, now) };
            }
        }
        foreach (var session in ended)
        {
            _ended.TryAdd(session.Id, new EndedSession(session.UserId, session.DeviceId, session.ItemId, session.Mode,
                session.EndReason ?? SessionEndReason.Revoked, session.EndedAt ?? now, session.ViewerId));
        }
    }

    public async Task<PlaybackResult<SessionStarted>> StartOrReplaceAsync(PlaybackStart start, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(start);
        var gate = UserLock(start.UserId);
        await gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var limits = new UserLimits(start.MaxStreams, start.MaxTranscodes);
            _limits[start.UserId] = limits;
            var now = time.GetUtcNow();
            Reservation reservation;
            OpenSession? previous = null;
            lock (_gate)
            {
                if (start.SessionId is { } sessionId)
                {
                    // 409 vor 429: eine beendete, fremde oder andere Session lässt sich nie ersetzen.
                    if (!_open.TryGetValue(sessionId, out previous) || previous.UserId != start.UserId || previous.DeviceId != start.DeviceId
                        || previous.ItemId != start.ItemId)
                    {
                        return PlaybackResult<SessionStarted>.Fail(409, PlaybackErrors.SessionNotReplaceable,
                            "This session cannot be changed. Start a new playback without sessionId.");
                    }
                }
                // Die eigene Session und jede offene desselben Devices (endet mit Replaced) zählen nicht mit (H-3).
                var others = ActiveSlots(now, o => o.DeviceId != start.DeviceId);
                var role = previous?.Role ?? PlaybackSessionRole.Normal;
                if (SessionRules.Refusal(new SessionSlot(start.UserId, start.Decision.Mode, role), others, limits, Playback.ServerMaxTranscodes) is { } refusal)
                    return LimitReached<SessionStarted>(refusal);
                reservation = new Reservation(start.UserId, start.DeviceId, start.Decision.Mode, role);
                _reserved.Add(reservation);
            }

            PlaybackResult<StoredStart> stored;
            try
            {
                stored = await store.StartAsync(start, cancellationToken).ConfigureAwait(false);
            }
            catch
            {
                lock (_gate)
                    _reserved.Remove(reservation);
                throw;
            }

            var ended = new List<(OpenSession Session, SessionEndReason Reason)>();
            OpenSession session;
            PlaybackSessionChangeKind kind;
            lock (_gate)
            {
                _reserved.Remove(reservation);
                if (stored.Value is not { } value)
                    return PlaybackResult<SessionStarted>.Fail(stored.Failure!);
                now = time.GetUtcNow();
                foreach (var replaced in value.Replaced)
                {
                    if (RemoveOpen(replaced, SessionEndReason.Replaced, now) is { } removed)
                        ended.Add((removed, SessionEndReason.Replaced));
                }
                var row = value.Session;
                // Beim Ersetzen bleiben Pause und Position aus dem Speicher (der Puffer kann der DB voraus sein).
                var current = previous is not null && _open.TryGetValue(row.Id, out var open) ? open : previous;
                session = new OpenSession(row.Id, row.UserId, row.DeviceId, row.ItemId, row.MediaVersionId, start.Decision, row.IsRemote,
                    start.PositionTicks is { } position ? Math.Max(0, position) : current?.PositionTicks ?? row.PositionTicks,
                    row.StartedAt, now, current?.PausedSince ?? row.PausedSince, row.Role, row.ChannelId, row.ViewerId, Reported: SessionState.Active);
                _open[row.Id] = session;
                kind = value.Kind;
            }
            foreach (var (s, reason) in ended)
                PublishEnded(s, reason, PlaybackSessionChangeKind.Replaced);
            events.Publish(new PlaybackSessionChanged(session.SessionId, kind == PlaybackSessionChangeKind.DecisionChanged
                ? PlaybackSessionChangeKind.DecisionChanged
                : PlaybackSessionChangeKind.Started));
            events.Publish(new SessionClientEvent(session.UserId, session.SessionId, session.ItemId, SessionState.Active));
            return PlaybackResult<SessionStarted>.Ok(new SessionStarted(session.SessionId, session.PositionTicks, kind));
        }
        finally
        {
            gate.Release();
        }
    }

    public ValueTask<SessionLiveness> CheckAsync(Guid sessionId, CancellationToken cancellationToken)
    {
        var now = time.GetUtcNow();
        OpenSession? open;
        bool blocked = false;
        lock (_gate)
        {
            if (_open.TryGetValue(sessionId, out open) && !TimedOut(open, now))
                blocked = StateOf(open, now) == SessionState.Dormant && !CanActivate(open, now);
        }
        if (open is not null)
        {
            if (TimedOut(open, now))
                return CloseIdleOneAsync(open, cancellationToken);
            return ValueTask.FromResult(new SessionLiveness(blocked ? SessionLivenessState.Blocked : SessionLivenessState.Alive, open.UserId, null));
        }
        return ValueTask.FromResult(FindEnded(sessionId) is { } ended
            ? new SessionLiveness(SessionLivenessState.Ended, ended.UserId, ended.Reason)
            : SessionLiveness.Unknown);
    }

    public void ApplyEnded(IReadOnlyCollection<SessionEnding> endings)
    {
        ArgumentNullException.ThrowIfNull(endings);
        var now = time.GetUtcNow();
        var ended = new List<(OpenSession Session, SessionEndReason Reason)>();
        lock (_gate)
        {
            foreach (var ending in endings)
            {
                switch (ending.Kind)
                {
                    case SessionEndingKind.Moved when ending.ItemId is { } itemId:
                        if (_open.TryGetValue(ending.SessionId, out var open))
                            _open[ending.SessionId] = open with { ItemId = itemId };
                        break;
                    case SessionEndingKind.Ended:
                    case SessionEndingKind.Deleted:
                        var reason = ending.Reason ?? SessionEndReason.Revoked;
                        if (RemoveOpen(ending.SessionId, reason, now) is { } removed)
                            ended.Add((removed, reason));
                        break;
                }
            }
        }
        foreach (var (session, reason) in ended)
            PublishEnded(session, reason, PlaybackSessionChangeKind.Ended);
    }

    public void Touch(Guid sessionId)
    {
        var now = time.GetUtcNow();
        lock (_gate)
        {
            // Medien-Abrufe während der Pause zählen nicht (D30), über dem Limit macht der Abruf die Session nicht aktiv.
            if (!_open.TryGetValue(sessionId, out var open) || open.PausedSince is not null)
                return;
            if (StateOf(open, now) == SessionState.Dormant && !CanActivate(open, now))
                return;
            _open[sessionId] = open with { LastStreamedAt = now };
        }
        buffer.Write(new PlaybackActivity(sessionId, now));
    }

    public void ApplyUserLimits(Guid userId, int? maxStreams, int? maxTranscodes) =>
        _limits[userId] = new UserLimits(maxStreams, maxTranscodes);

    /// <summary>Gemerkte Grenzen eines Users oder <c>null</c> (für Tests).</summary>
    public (int? MaxStreams, int? MaxTranscodes)? LimitsOf(Guid userId) =>
        _limits.TryGetValue(userId, out var limits) ? (limits.MaxStreams, limits.MaxTranscodes) : null;

    public void MarkBlocked(Guid sessionId, string? blockedBy)
    {
        lock (_gate)
        {
            if (_open.TryGetValue(sessionId, out var open))
                _open[sessionId] = open with { BlockedBy = blockedBy };
        }
    }

    public async Task<PlaybackResult<SessionView>> ReportProgressAsync(Guid sessionId, Guid userId, long positionTicks, bool paused, CancellationToken cancellationToken)
    {
        // Eine idle Session schließt die Prüfung selbst (Timeout), danach antwortet sie mit state=ended.
        await CheckAsync(sessionId, cancellationToken).ConfigureAwait(false);
        bool preloaded;
        lock (_gate)
            preloaded = _open.TryGetValue(sessionId, out var candidate) && candidate.UserId == userId && candidate.Role == PlaybackSessionRole.Preloaded;
        if (preloaded)
            await PromoteAsync(sessionId, cancellationToken).ConfigureAwait(false);
        var now = time.GetUtcNow();
        var position = Math.Max(0, positionTicks);
        OpenSession updated;
        bool counted;
        lock (_gate)
        {
            if (!_open.TryGetValue(sessionId, out var open) || open.UserId != userId)
                return EndedOrNotFound(sessionId, userId, isAdmin: false);
            DateTimeOffset? pausedSince = paused ? open.PausedSince ?? now : null;
            var candidate = open with { PausedSince = pausedSince };
            // Progress wird immer gespeichert, zählt aber nur als Aktivität, wenn die Pause-Regel und die Limits es zulassen (D30).
            counted = SessionRules.ProgressCounts(Playback, pausedSince, now)
                && (StateOf(candidate, now) == SessionState.Active || CanActivate(candidate, now));
            updated = candidate with { PositionTicks = position, LastStreamedAt = counted ? now : open.LastStreamedAt };
            _open[sessionId] = updated;
            buffer.Write(new PlaybackActivity(sessionId, updated.LastStreamedAt, position, PausedChanged: pausedSince != open.PausedSince, pausedSince));
            return PlaybackResult<SessionView>.Ok(View(updated, now));
        }
    }

    public async Task<PlaybackResult<SessionView>> StopAsync(Guid sessionId, Guid userId, bool isAdmin, CancellationToken cancellationToken)
    {
        OpenSession? open;
        lock (_gate)
            _open.TryGetValue(sessionId, out open);
        if (open is null || (open.UserId != userId && !isAdmin))
            return EndedOrNotFound(sessionId, userId, isAdmin);
        await buffer.FlushAsync(cancellationToken).ConfigureAwait(false);
        var reason = await CloseAsync(open, SessionEndReason.Stopped, cancellationToken).ConfigureAwait(false);
        if (reason == SessionEndReason.Stopped && open.Role != PlaybackSessionRole.Preloaded)
        {
            if (open.UserId == userId)
                await PromotePreloadOfAsync(open.DeviceId, cancellationToken).ConfigureAwait(false);
            else if (PreloadOf(open.DeviceId) is { } preload)
                await CloseAsync(preload, SessionEndReason.Stopped, cancellationToken).ConfigureAwait(false);
        }
        return EndedOrNotFound(sessionId, userId, isAdmin);
    }

    public async ValueTask<SessionView?> GetAsync(Guid sessionId, Guid userId, bool isAdmin, CancellationToken cancellationToken)
    {
        // Wie ISessionLiveness: Ist die Aktivität zu alt, schließt die Abfrage die Session selbst (Timeout).
        await CheckAsync(sessionId, cancellationToken).ConfigureAwait(false);
        lock (_gate)
        {
            if (_open.TryGetValue(sessionId, out var open))
                return open.UserId == userId || isAdmin ? View(open, time.GetUtcNow()) : null;
        }
        return EndedOrNotFound(sessionId, userId, isAdmin).Value;
    }

    /// <summary>
    /// Timer <c>session-timeout</c> (H-9): meldet zuerst die Übergänge aktiv ↔ ruhend seit dem letzten Lauf als Client-Event
    /// <c>session</c>, dann schließt er idle Sessions mit <c>Timeout</c> und vergisst alte beendete IDs.
    /// </summary>
    public async Task<int> CloseIdleAsync(CancellationToken cancellationToken)
    {
        var now = time.GetUtcNow();
        var changed = new List<OpenSession>();
        List<OpenSession> idle;
        lock (_gate)
        {
            foreach (var open in _open.Values.ToList())
            {
                if (TimedOut(open, now))
                    continue;
                var state = StateOf(open, now);
                if (state == open.Reported)
                    continue;
                var updated = open with { Reported = state };
                _open[open.SessionId] = updated;
                changed.Add(updated);
            }
            idle = [.. _open.Values.Where(o => TimedOut(o, now))];
        }
        foreach (var session in changed)
            events.Publish(new SessionClientEvent(session.UserId, session.SessionId, session.ItemId, session.Reported));

        var closed = 0;
        foreach (var candidate in idle)
        {
            OpenSession? open;
            lock (_gate)
            {
                // A promotion earlier in this loop turns a timed-out preload into a current session.
                if (!_open.TryGetValue(candidate.SessionId, out open) || !TimedOut(open, time.GetUtcNow()))
                    continue;
            }
            await CloseIdleOneAsync(open, cancellationToken).ConfigureAwait(false);
            closed++;
        }
        foreach (var (id, ended) in _ended.Where(e => now - e.Value.EndedAt > IdleLimit).ToList())
            _ended.TryRemove(new KeyValuePair<Guid, EndedSession>(id, ended));
        return closed;
    }

    public IReadOnlyList<ActiveSession> Snapshot()
    {
        var now = time.GetUtcNow();
        lock (_gate)
            return [.. _open.Values.OrderBy(o => o.StartedAt).Select(o => Active(o, now))];
    }

    public ActiveSession? Find(Guid sessionId)
    {
        lock (_gate)
            return _open.TryGetValue(sessionId, out var open) ? Active(open, time.GetUtcNow()) : null;
    }

    public async Task<PlaybackResult<SessionStarted>> OpenAsync(SessionOpen open, CancellationToken cancellationToken)
    {
        SessionOpenRules.Validate(open);
        var start = open.Start;
        var gate = UserLock(start.UserId);
        await gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var limits = new UserLimits(start.MaxStreams, start.MaxTranscodes);
            _limits[start.UserId] = limits;
            var now = time.GetUtcNow();
            Reservation reservation;
            lock (_gate)
            {
                if (open.AdvanceFrom is { } from && AdvanceRefusal(open, from) is { } refusal)
                    return refusal;
                var others = ActiveSlots(now, o => !EndedBy(o, open));
                if (SessionRules.Refusal(new SessionSlot(start.UserId, start.Decision.Mode, open.Role), others, limits, Playback.ServerMaxTranscodes) is { } limit)
                    return LimitReached<SessionStarted>(limit);
                reservation = new Reservation(start.UserId, start.DeviceId, start.Decision.Mode, open.Role);
                _reserved.Add(reservation);
            }

            PlaybackResult<StoredStart> stored;
            try
            {
                stored = await store.OpenAsync(start, open.Role, open.ChannelId, open.ViewerId, open.AdvanceFrom, cancellationToken).ConfigureAwait(false);
            }
            catch
            {
                lock (_gate)
                    _reserved.Remove(reservation);
                throw;
            }

            var reason = open.Replace == SessionReplacement.Advance ? SessionEndReason.Advanced : SessionEndReason.Replaced;
            var ended = new List<OpenSession>();
            OpenSession session;
            StoredStart value;
            lock (_gate)
            {
                _reserved.Remove(reservation);
                if (stored.Value is null)
                    return PlaybackResult<SessionStarted>.Fail(stored.Failure!);
                value = stored.Value;
                now = time.GetUtcNow();
                var row = value.Session;
                session = new OpenSession(row.Id, row.UserId, row.DeviceId, row.ItemId, row.MediaVersionId, start.Decision, row.IsRemote,
                    row.PositionTicks, row.StartedAt, now, null, row.Role, row.ChannelId, row.ViewerId, Reported: SessionState.Active);
                // Ending and opening in one block, so FindByViewer never sees a gap during an advance.
                foreach (var id in value.Replaced)
                {
                    if (RemoveOpen(id, reason, now) is { } removed)
                        ended.Add(removed);
                }
                _open[row.Id] = session;
            }
            foreach (var removed in ended)
                PublishEnded(removed, reason, PlaybackSessionChangeKind.Replaced);
            events.Publish(new PlaybackSessionChanged(session.SessionId, PlaybackSessionChangeKind.Started));
            events.Publish(new SessionClientEvent(session.UserId, session.SessionId, session.ItemId, SessionState.Active));
            return PlaybackResult<SessionStarted>.Ok(new SessionStarted(session.SessionId, session.PositionTicks, value.Kind));
        }
        finally
        {
            gate.Release();
        }
    }

    public async Task<bool> PromoteAsync(Guid sessionId, CancellationToken cancellationToken)
    {
        OpenSession? preload;
        lock (_gate)
            _open.TryGetValue(sessionId, out preload);
        if (preload is null || preload.Role != PlaybackSessionRole.Preloaded)
            return false;
        var gate = UserLock(preload.UserId);
        await gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            // The DB must hold the last activity before a dormant current session hands its LastStreamedAt over.
            await buffer.FlushAsync(cancellationToken).ConfigureAwait(false);
            DateTimeOffset? takeOver = null;
            lock (_gate)
            {
                if (!_open.TryGetValue(sessionId, out preload) || preload.Role != PlaybackSessionRole.Preloaded)
                    return false;
                var now = time.GetUtcNow();
                if (CurrentOf(preload.DeviceId) is { } current)
                {
                    if (StateOf(current, now) == SessionState.Dormant)
                        takeOver = current.LastStreamedAt;
                }
                else if (!CanActivate(preload with { Role = PlaybackSessionRole.Normal }, now))
                {
                    // No slot to take over: promoted as dormant, so blockedBy=limit applies until a slot frees up.
                    var dormant = SnugshelfDbContext.TruncateToMicroseconds(now - TimeSpan.FromSeconds(Playback.ActiveStreamSeconds + 1));
                    takeOver = dormant < preload.LastStreamedAt ? dormant : preload.LastStreamedAt;
                }
            }

            var advanced = await store.PromoteAsync(sessionId, preload.DeviceId, takeOver, cancellationToken).ConfigureAwait(false);
            if (advanced is null)
                return false;

            var ended = new List<OpenSession>();
            OpenSession? promoted = null;
            SessionState state = SessionState.Active;
            lock (_gate)
            {
                var now = time.GetUtcNow();
                foreach (var id in advanced)
                {
                    if (RemoveOpen(id, SessionEndReason.Advanced, now) is { } removed)
                        ended.Add(removed);
                }
                if (_open.TryGetValue(sessionId, out var still))
                {
                    promoted = still with { Role = PlaybackSessionRole.Normal, LastStreamedAt = takeOver ?? still.LastStreamedAt };
                    state = StateOf(promoted, now);
                    promoted = promoted with { Reported = state };
                    _open[sessionId] = promoted;
                }
            }
            foreach (var removed in ended)
                PublishEnded(removed, SessionEndReason.Advanced, PlaybackSessionChangeKind.Replaced);
            if (promoted is not null)
            {
                events.Publish(new PlaybackSessionChanged(promoted.SessionId, PlaybackSessionChangeKind.DecisionChanged));
                events.Publish(new SessionClientEvent(promoted.UserId, promoted.SessionId, promoted.ItemId, state));
            }
            return true;
        }
        finally
        {
            gate.Release();
        }
    }

    public async Task<PlaybackResult<SessionStarted>> SetModeAsync(Guid sessionId, PlaybackMode mode, int? maxTranscodes, CancellationToken cancellationToken)
    {
        OpenSession? open;
        lock (_gate)
            _open.TryGetValue(sessionId, out open);
        if (open is null)
            return SessionNotFound<SessionStarted>();
        if (open.Role != PlaybackSessionRole.Live)
            throw new ArgumentException($"Only a live session changes its mode, this one is {open.Role}.", nameof(sessionId));
        var gate = UserLock(open.UserId);
        await gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var limits = _limits.GetValueOrDefault(open.UserId);
            if (maxTranscodes is not null)
            {
                limits = limits with { MaxTranscodes = maxTranscodes };
                _limits[open.UserId] = limits;
            }
            Reservation reservation;
            lock (_gate)
            {
                if (!_open.TryGetValue(sessionId, out open))
                    return SessionNotFound<SessionStarted>();
                // Back to the shared stream never needs more than the session already holds.
                if (mode != PlaybackMode.Live && SessionRules.Refusal(new SessionSlot(open.UserId, mode, open.Role),
                        ActiveSlots(time.GetUtcNow(), o => o.SessionId != sessionId), limits, Playback.ServerMaxTranscodes) is { } refusal)
                    return LimitReached<SessionStarted>(refusal);
                reservation = new Reservation(open.UserId, open.DeviceId, mode, open.Role);
                _reserved.Add(reservation);
            }

            bool stored;
            try
            {
                stored = await store.SetModeAsync(sessionId, mode, cancellationToken).ConfigureAwait(false);
            }
            catch
            {
                lock (_gate)
                    _reserved.Remove(reservation);
                throw;
            }

            OpenSession changed;
            SessionState state;
            lock (_gate)
            {
                _reserved.Remove(reservation);
                if (!stored || !_open.TryGetValue(sessionId, out var current))
                    return SessionNotFound<SessionStarted>();
                changed = current with { Decision = current.Decision with { Mode = mode } };
                _open[sessionId] = changed;
                state = StateOf(changed, time.GetUtcNow());
            }
            events.Publish(new PlaybackSessionChanged(sessionId, PlaybackSessionChangeKind.DecisionChanged));
            events.Publish(new SessionClientEvent(changed.UserId, sessionId, changed.ItemId, state));
            return PlaybackResult<SessionStarted>.Ok(new SessionStarted(sessionId, changed.PositionTicks, PlaybackSessionChangeKind.DecisionChanged));
        }
        finally
        {
            gate.Release();
        }
    }

    public Guid? FindByViewer(Guid viewerId)
    {
        lock (_gate)
            return _open.Values.FirstOrDefault(o => o.ViewerId == viewerId)?.SessionId;
    }

    public bool TryAcquireRunSlot(string key)
    {
        ArgumentException.ThrowIfNullOrEmpty(key);
        lock (_gate)
        {
            if (_runSlots.Contains(key))
                return true;
            if (!SessionRules.Allows(RunSlot, ActiveSlots(time.GetUtcNow(), _ => true), new UserLimits(null, null), Playback.ServerMaxTranscodes))
                return false;
            _runSlots.Add(key);
            return true;
        }
    }

    public void ReleaseRunSlot(string key)
    {
        ArgumentException.ThrowIfNullOrEmpty(key);
        lock (_gate)
            _runSlots.Remove(key);
    }

    /// <summary>Keys of the held run slots (for tests).</summary>
    public IReadOnlyCollection<string> HeldRunSlots
    {
        get
        {
            lock (_gate)
                return [.. _runSlots.Order(StringComparer.Ordinal)];
        }
    }

    private SemaphoreSlim UserLock(Guid userId) => _userLocks.GetOrAdd(userId, _ => new SemaphoreSlim(1, 1));

    /// <summary>Under <c>_gate</c>: does this open end <paramref name="session"/>?</summary>
    private static bool EndedBy(OpenSession session, SessionOpen open) => open.Replace switch
    {
        SessionReplacement.Device => session.DeviceId == open.Start.DeviceId,
        SessionReplacement.PreloadedOfDevice => session.DeviceId == open.Start.DeviceId && session.Role == PlaybackSessionRole.Preloaded,
        _ => session.SessionId == open.AdvanceFrom,
    };

    /// <summary>
    /// Under <c>_gate</c>: 409 for another user's or device's session (or a preloaded one), 404 for an ended one, the
    /// viewer's successor for a session an earlier advance of the same viewer ended, <c>null</c> to go on.
    /// </summary>
    private PlaybackResult<SessionStarted>? AdvanceRefusal(SessionOpen open, Guid from)
    {
        var start = open.Start;
        if (_open.TryGetValue(from, out var current))
        {
            return current.UserId == start.UserId && current.DeviceId == start.DeviceId && current.Role != PlaybackSessionRole.Preloaded
                ? null
                : NotReplaceable();
        }
        if (FindEnded(from) is not { } ended)
            return SessionNotFound<SessionStarted>();
        if (ended.UserId != start.UserId || ended.DeviceId != start.DeviceId)
            return NotReplaceable();
        if (ended.Reason == SessionEndReason.Advanced && open.ViewerId is { } viewer && ended.ViewerId == viewer
            && _open.Values.FirstOrDefault(o => o.ViewerId == viewer) is { } successor)
            return PlaybackResult<SessionStarted>.Ok(new SessionStarted(successor.SessionId, successor.PositionTicks, PlaybackSessionChangeKind.Replaced));
        return SessionNotFound<SessionStarted>();

        static PlaybackResult<SessionStarted> NotReplaceable() => PlaybackResult<SessionStarted>.Fail(409, PlaybackErrors.SessionNotReplaceable,
            "This session cannot be advanced by this device.");
    }

    /// <summary>Under <c>_gate</c>: the device's open session that is not preloaded.</summary>
    private OpenSession? CurrentOf(Guid deviceId) =>
        _open.Values.FirstOrDefault(o => o.DeviceId == deviceId && o.Role != PlaybackSessionRole.Preloaded);

    private OpenSession? PreloadOf(Guid deviceId)
    {
        lock (_gate)
            return _open.Values.FirstOrDefault(o => o.DeviceId == deviceId && o.Role == PlaybackSessionRole.Preloaded);
    }

    /// <summary>After the current session ended <c>Stopped</c> by its user or <c>Timeout</c>: the device's preload takes over.</summary>
    private async Task PromotePreloadOfAsync(Guid deviceId, CancellationToken cancellationToken)
    {
        if (PreloadOf(deviceId) is { } preload && !TimedOut(preload, time.GetUtcNow()))
            await PromoteAsync(preload.SessionId, cancellationToken).ConfigureAwait(false);
    }

    private async ValueTask<SessionLiveness> CloseIdleOneAsync(OpenSession open, CancellationToken cancellationToken)
    {
        // EndedAt = LastStreamedAt der DB (M-2): vorher den Puffer schreiben, damit die DB die letzte Aktivität kennt.
        await buffer.FlushAsync(cancellationToken).ConfigureAwait(false);
        var reason = await CloseAsync(open, SessionEndReason.Timeout, cancellationToken).ConfigureAwait(false);
        if (reason == SessionEndReason.Timeout && open.Role != PlaybackSessionRole.Preloaded)
            await PromotePreloadOfAsync(open.DeviceId, cancellationToken).ConfigureAwait(false);
        return new SessionLiveness(SessionLivenessState.Ended, open.UserId, reason);
    }

    /// <summary>
    /// Schließt bedingt in der DB und zieht den Speicher nach. Hat ein anderer Weg die Session schon geschlossen, gilt sein
    /// Grund (der erste gewinnt).
    /// </summary>
    private async Task<SessionEndReason> CloseAsync(OpenSession open, SessionEndReason reason, CancellationToken cancellationToken)
    {
        var effective = reason;
        if (!await store.CloseAsync(open.SessionId, reason, cancellationToken).ConfigureAwait(false))
        {
            if (FindEnded(open.SessionId) is { } known)
                return known.Reason;
            effective = await store.EndReasonOfAsync(open.SessionId, cancellationToken).ConfigureAwait(false) ?? reason;
        }
        OpenSession? removed;
        lock (_gate)
            removed = RemoveOpen(open.SessionId, effective, time.GetUtcNow());
        if (removed is not null)
            PublishEnded(removed, effective, PlaybackSessionChangeKind.Ended);
        return FindEnded(open.SessionId)?.Reason ?? effective;
    }

    /// <summary>Unter <c>_gate</c>: Session aus dem Speicher nehmen und als beendet merken. Der erste Grund gewinnt.</summary>
    private OpenSession? RemoveOpen(Guid sessionId, SessionEndReason reason, DateTimeOffset now)
    {
        if (!_open.Remove(sessionId, out var open))
            return null;
        _ended.TryAdd(sessionId, new EndedSession(open.UserId, open.DeviceId, open.ItemId, open.Decision.Mode, reason, now, open.ViewerId));
        return open;
    }

    private void PublishEnded(OpenSession open, SessionEndReason reason, PlaybackSessionChangeKind kind)
    {
        events.Publish(new PlaybackSessionChanged(open.SessionId, kind, reason));
        events.Publish(new SessionClientEvent(open.UserId, open.SessionId, open.ItemId, SessionState.Ended, reason));
    }

    /// <summary>Unter <c>_gate</c>: aktive Sessions und laufende Starts, die <paramref name="include"/> erfüllen.</summary>
    private List<SessionSlot> ActiveSlots(DateTimeOffset now, Func<OpenSession, bool> include)
    {
        var slots = _open.Values.Where(o => include(o) && StateOf(o, now) == SessionState.Active)
            .Select(Slot).ToList();
        slots.AddRange(_reserved.Select(r => new SessionSlot(r.UserId, r.Mode, r.Role)));
        slots.AddRange(_runSlots.Select(_ => RunSlot));
        return slots;
    }

    /// <summary>Unter <c>_gate</c>: dürfte die ruhende Session wieder aktiv werden?</summary>
    private bool CanActivate(OpenSession open, DateTimeOffset now) =>
        SessionRules.Allows(Slot(open), ActiveSlots(now, o => o.SessionId != open.SessionId),
            _limits.GetValueOrDefault(open.UserId), Playback.ServerMaxTranscodes);

    private static SessionSlot Slot(OpenSession open) => new(open.UserId, open.Decision.Mode, open.Role);

    private EndedSession? FindEnded(Guid sessionId) =>
        _ended.TryGetValue(sessionId, out var ended) && time.GetUtcNow() - ended.EndedAt <= IdleLimit ? ended : null;

    private PlaybackResult<SessionView> EndedOrNotFound(Guid sessionId, Guid userId, bool isAdmin) =>
        FindEnded(sessionId) is { } ended && (ended.UserId == userId || isAdmin)
            ? PlaybackResult<SessionView>.Ok(new SessionView(sessionId, ended.ItemId, ended.Mode, SessionState.Ended, ended.Reason))
            : SessionNotFound<SessionView>();

    private static PlaybackResult<T> SessionNotFound<T>() =>
        PlaybackResult<T>.Fail(404, PlaybackErrors.SessionNotFound, "Session not found.");

    private static PlaybackResult<T> LimitReached<T>(SessionLimitRefusal refusal) =>
        PlaybackResult<T>.Fail(429, PlaybackErrors.LimitReached, "The playback limit is reached. Stop another playback first.", refusal.Kind switch
        {
            SessionLimitKind.Streams => ProblemText.Of("problems.playback.limit_reached.streams", ("max", refusal.Max)),
            SessionLimitKind.Transcodes => ProblemText.Of("problems.playback.limit_reached.transcodes", ("max", refusal.Max)),
            _ => ProblemText.Of("problems.playback.limit_reached.server"),
        });

    /// <summary>Idle (<c>Playback:StreamIdleHours</c>) or an unpromoted preload past <c>LiveTv:PreloadTimeoutSeconds</c>: ends <c>Timeout</c>.</summary>
    private bool TimedOut(OpenSession open, DateTimeOffset now) =>
        SessionRules.IsIdle(Playback, open.LastStreamedAt, now)
        || (open.Role == PlaybackSessionRole.Preloaded && SessionRules.PreloadExpired(open.StartedAt, settings.LiveTv.PreloadTimeoutSeconds, now));

    private SessionState StateOf(OpenSession open, DateTimeOffset now) => SessionRules.StateOf(Playback, open.LastStreamedAt, open.PausedSince, now);

    /// <summary>Unter <c>_gate</c>. <c>blockedBy</c>: <c>transcode_space</c> von <c>m3-transcode</c>, sonst <c>limit</c>, wenn ruhend über dem Limit.</summary>
    private SessionView View(OpenSession open, DateTimeOffset now)
    {
        var state = StateOf(open, now);
        var blockedBy = open.BlockedBy ?? (state == SessionState.Dormant && !CanActivate(open, now) ? SessionView.BlockedByLimit : null);
        return new(open.SessionId, open.ItemId, open.Decision.Mode, state, BlockedBy: blockedBy);
    }

    private ActiveSession Active(OpenSession o, DateTimeOffset now) =>
        new(o.SessionId, o.UserId, o.DeviceId, o.ItemId, o.MediaVersionId, o.Decision, o.IsRemote, o.PositionTicks, o.StartedAt,
            o.LastStreamedAt, o.PausedSince, StateOf(o, now));

    /// <summary>
    /// Eine offene Session. <see cref="LastStreamedAt"/> ist die letzte gezählte Aktivität (Grundlage für aktiv/ruhend und
    /// Timeout), <see cref="Reported"/> der zuletzt per SSE gemeldete Zustand (Timer <c>session-timeout</c>).
    /// </summary>
    private sealed record OpenSession(
        Guid SessionId,
        Guid UserId,
        Guid DeviceId,
        Guid ItemId,
        Guid MediaVersionId,
        PlaybackDecision Decision,
        bool IsRemote,
        long PositionTicks,
        DateTimeOffset StartedAt,
        DateTimeOffset LastStreamedAt,
        DateTimeOffset? PausedSince,
        PlaybackSessionRole Role,
        Guid? ChannelId = null,
        Guid? ViewerId = null,
        string? BlockedBy = null,
        SessionState Reported = SessionState.Active);

    /// <summary>Ein Start zwischen Limit-Prüfung und Commit (H-2).</summary>
    private sealed record Reservation(Guid UserId, Guid DeviceId, PlaybackMode Mode, PlaybackSessionRole Role);

    private sealed record EndedSession(Guid UserId, Guid DeviceId, Guid ItemId, PlaybackMode Mode, SessionEndReason Reason, DateTimeOffset EndedAt,
        Guid? ViewerId);
}
