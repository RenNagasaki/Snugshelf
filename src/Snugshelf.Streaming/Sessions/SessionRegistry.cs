using System.Collections.Concurrent;
using Snugshelf.Core.Configuration;
using Snugshelf.Core.Entities;
using Snugshelf.Core.Events;
using Snugshelf.Core.Playback;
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
/// </list>
/// </summary>
public sealed class SessionRegistry(
    PlaybackSessionStore store,
    IPlaybackWriteBuffer buffer,
    IEventBus events,
    SnugshelfSettings settings,
    TimeProvider time) : ISessionRegistry
{
    private readonly Lock _gate = new();
    private readonly Dictionary<Guid, OpenSession> _open = [];
    private readonly ConcurrentDictionary<Guid, EndedSession> _ended = new();
    private readonly ConcurrentDictionary<Guid, SemaphoreSlim> _userLocks = new();
    private readonly ConcurrentDictionary<Guid, UserLimits> _limits = new();
    private readonly List<Reservation> _reserved = [];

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
                    session.IsRemote, session.PositionTicks, session.StartedAt, session.LastStreamedAt, session.PausedSince, session.Role);
                _open[session.Id] = loaded with { Reported = StateOf(loaded, now) };
            }
        }
        foreach (var session in ended)
        {
            _ended.TryAdd(session.Id, new EndedSession(session.UserId, session.ItemId, session.Mode, session.EndReason ?? SessionEndReason.Revoked,
                session.EndedAt ?? now));
        }
    }

    public async Task<PlaybackResult<SessionStarted>> StartOrReplaceAsync(PlaybackStart start, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(start);
        var gate = _userLocks.GetOrAdd(start.UserId, _ => new SemaphoreSlim(1, 1));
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
                if (!SessionRules.Allows(new SessionSlot(start.UserId, start.Decision.Mode, PlaybackSessionRole.Normal), others, limits,
                        Playback.ServerMaxTranscodes))
                    return LimitReached<SessionStarted>();
                reservation = new Reservation(start.UserId, start.DeviceId, start.Decision.Mode, PlaybackSessionRole.Normal);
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
                    row.StartedAt, now, current?.PausedSince ?? row.PausedSince, row.Role, Reported: SessionState.Active);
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
            if (_open.TryGetValue(sessionId, out open) && !SessionRules.IsIdle(Playback, open.LastStreamedAt, now))
                blocked = StateOf(open, now) == SessionState.Dormant && !CanActivate(open, now);
        }
        if (open is not null)
        {
            if (SessionRules.IsIdle(Playback, open.LastStreamedAt, now))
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
        await CloseAsync(open, SessionEndReason.Stopped, cancellationToken).ConfigureAwait(false);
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
                if (SessionRules.IsIdle(Playback, open.LastStreamedAt, now))
                    continue;
                var state = StateOf(open, now);
                if (state == open.Reported)
                    continue;
                var updated = open with { Reported = state };
                _open[open.SessionId] = updated;
                changed.Add(updated);
            }
            idle = [.. _open.Values.Where(o => SessionRules.IsIdle(Playback, o.LastStreamedAt, now))];
        }
        foreach (var session in changed)
            events.Publish(new SessionClientEvent(session.UserId, session.SessionId, session.ItemId, session.Reported));

        foreach (var open in idle)
            await CloseIdleOneAsync(open, cancellationToken).ConfigureAwait(false);
        foreach (var (id, ended) in _ended.Where(e => now - e.Value.EndedAt > IdleLimit).ToList())
            _ended.TryRemove(new KeyValuePair<Guid, EndedSession>(id, ended));
        return idle.Count;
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

    private async ValueTask<SessionLiveness> CloseIdleOneAsync(OpenSession open, CancellationToken cancellationToken)
    {
        // EndedAt = LastStreamedAt der DB (M-2): vorher den Puffer schreiben, damit die DB die letzte Aktivität kennt.
        await buffer.FlushAsync(cancellationToken).ConfigureAwait(false);
        var reason = await CloseAsync(open, SessionEndReason.Timeout, cancellationToken).ConfigureAwait(false);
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
        _ended.TryAdd(sessionId, new EndedSession(open.UserId, open.ItemId, open.Decision.Mode, reason, now));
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
            : PlaybackResult<SessionView>.Fail(404, PlaybackErrors.SessionNotFound, "Session not found.");

    private static PlaybackResult<T> LimitReached<T>() =>
        PlaybackResult<T>.Fail(429, PlaybackErrors.LimitReached, "The playback limit is reached. Stop another playback first.");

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
        string? BlockedBy = null,
        SessionState Reported = SessionState.Active);

    /// <summary>Ein Start zwischen Limit-Prüfung und Commit (H-2).</summary>
    private sealed record Reservation(Guid UserId, Guid DeviceId, PlaybackMode Mode, PlaybackSessionRole Role);

    private sealed record EndedSession(Guid UserId, Guid ItemId, PlaybackMode Mode, SessionEndReason Reason, DateTimeOffset EndedAt);
}
