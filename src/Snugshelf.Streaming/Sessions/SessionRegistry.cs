using System.Collections.Concurrent;
using Snugshelf.Core.Configuration;
using Snugshelf.Core.Entities;
using Snugshelf.Core.Events;
using Snugshelf.Core.Playback;
using Snugshelf.Data.Playback;

namespace Snugshelf.Streaming.Sessions;

/// <summary>
/// Session-Register, Fassung Welle 0 (D81): ein Durchstich ohne Limits, damit <c>m3-sessions</c>, <c>m3-direct</c> und
/// <c>m3-transcode</c> gegen echten Code testen. Offene Sessions im Speicher (eine Instanz, D26), beendete mit Grund bis
/// <c>Playback:StreamIdleHours</c> (M-6). DB nur über <see cref="PlaybackSessionStore"/>, Aktivität über den
/// Schreibpuffer. Starts je User nacheinander (Sperre bis nach dem Commit, H-4), dort prüft <c>m3-sessions</c> die Limits.
/// Nach jedem Commit <see cref="PlaybackSessionChanged"/> und das Client-Event <c>session</c>.
/// </summary>
public sealed class SessionRegistry(
    PlaybackSessionStore store,
    IPlaybackWriteBuffer buffer,
    IEventBus events,
    SnugshelfSettings settings,
    TimeProvider time) : ISessionRegistry
{
    private readonly ConcurrentDictionary<Guid, OpenSession> _open = new();
    private readonly ConcurrentDictionary<Guid, EndedSession> _ended = new();
    private readonly ConcurrentDictionary<Guid, SemaphoreSlim> _userLocks = new();
    private readonly ConcurrentDictionary<Guid, UserLimits> _limits = new();

    private TimeSpan IdleLimit => TimeSpan.FromHours(settings.Playback.StreamIdleHours);

    public async Task LoadAsync(CancellationToken cancellationToken)
    {
        foreach (var session in await store.LoadOpenAsync(cancellationToken).ConfigureAwait(false))
        {
            var decision = PlaybackJson.ReadDecision(session.Decision) ?? new PlaybackDecision(session.Mode, [], null, null, null, false);
            _open[session.Id] = new OpenSession(session.Id, session.UserId, session.DeviceId, session.ItemId, session.MediaVersionId, decision,
                session.IsRemote, session.PositionTicks, session.StartedAt, session.LastStreamedAt, session.PausedSince);
        }
    }

    public async Task<PlaybackResult<SessionStarted>> StartOrReplaceAsync(PlaybackStart start, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(start);
        var gate = _userLocks.GetOrAdd(start.UserId, _ => new SemaphoreSlim(1, 1));
        await gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            // Hier prüft m3-sessions MaxStreams, MaxTranscodes und Playback:ServerMaxTranscodes (D30), Welle 0 ohne Limits.
            _limits[start.UserId] = new UserLimits(start.MaxStreams, start.MaxTranscodes);
            var stored = await store.StartAsync(start, cancellationToken).ConfigureAwait(false);
            if (stored.Value is not { } value)
                return PlaybackResult<SessionStarted>.Fail(stored.Failure!);

            var now = time.GetUtcNow();
            foreach (var replaced in value.Replaced)
                End(replaced, SessionEndReason.Replaced, now, PlaybackSessionChangeKind.Replaced);
            var session = value.Session;
            _open[session.Id] = new OpenSession(session.Id, session.UserId, session.DeviceId, session.ItemId, session.MediaVersionId, start.Decision,
                session.IsRemote, session.PositionTicks, session.StartedAt, session.LastStreamedAt, session.PausedSince);
            events.Publish(new PlaybackSessionChanged(session.Id, value.Kind == PlaybackSessionChangeKind.DecisionChanged
                ? PlaybackSessionChangeKind.DecisionChanged
                : PlaybackSessionChangeKind.Started));
            events.Publish(new SessionClientEvent(session.UserId, session.Id, session.ItemId, SessionState.Active));
            return PlaybackResult<SessionStarted>.Ok(new SessionStarted(session.Id, session.PositionTicks, value.Kind));
        }
        finally
        {
            gate.Release();
        }
    }

    public ValueTask<SessionLiveness> CheckAsync(Guid sessionId, CancellationToken cancellationToken)
    {
        if (_open.TryGetValue(sessionId, out var open))
        {
            if (time.GetUtcNow() - open.LastStreamedAt <= IdleLimit)
                return ValueTask.FromResult(new SessionLiveness(SessionLivenessState.Alive, open.UserId, null));
            return CloseIdleOneAsync(open, cancellationToken);
        }
        return ValueTask.FromResult(FindEnded(sessionId) is { } ended
            ? new SessionLiveness(SessionLivenessState.Ended, ended.UserId, ended.Reason)
            : SessionLiveness.Unknown);
    }

    public void ApplyEnded(IReadOnlyCollection<SessionEnding> endings)
    {
        ArgumentNullException.ThrowIfNull(endings);
        var now = time.GetUtcNow();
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
                    End(ending.SessionId, ending.Reason ?? SessionEndReason.Revoked, now, PlaybackSessionChangeKind.Ended);
                    break;
            }
        }
    }

    public void Touch(Guid sessionId)
    {
        if (!_open.TryGetValue(sessionId, out var open) || open.PausedSince is not null)
            return;
        var now = time.GetUtcNow();
        _open[sessionId] = open with { LastStreamedAt = now };
        buffer.Write(new PlaybackActivity(sessionId, now));
    }

    public void ApplyUserLimits(Guid userId, int? maxStreams, int? maxTranscodes) =>
        _limits[userId] = new UserLimits(maxStreams, maxTranscodes);

    /// <summary>Gemerkte Grenzen eines Users oder <c>null</c> (für <c>m3-sessions</c> und Tests).</summary>
    public (int? MaxStreams, int? MaxTranscodes)? LimitsOf(Guid userId) =>
        _limits.TryGetValue(userId, out var limits) ? (limits.MaxStreams, limits.MaxTranscodes) : null;

    public void MarkBlocked(Guid sessionId, string? blockedBy)
    {
        if (_open.TryGetValue(sessionId, out var open))
            _open[sessionId] = open with { BlockedBy = blockedBy };
    }

    public Task<PlaybackResult<SessionView>> ReportProgressAsync(Guid sessionId, Guid userId, long positionTicks, bool paused, CancellationToken cancellationToken)
    {
        if (!_open.TryGetValue(sessionId, out var open) || open.UserId != userId)
            return Task.FromResult(EndedOrNotFound(sessionId, userId, isAdmin: false));
        var now = time.GetUtcNow();
        DateTimeOffset? pausedSince = paused ? open.PausedSince ?? now : null;
        var position = Math.Max(0, positionTicks);
        var updated = open with { PositionTicks = position, LastStreamedAt = now, PausedSince = pausedSince };
        _open[sessionId] = updated;
        buffer.Write(new PlaybackActivity(sessionId, now, position, PausedChanged: pausedSince != open.PausedSince, pausedSince));
        return Task.FromResult(PlaybackResult<SessionView>.Ok(View(updated, now)));
    }

    public async Task<PlaybackResult<SessionView>> StopAsync(Guid sessionId, Guid userId, bool isAdmin, CancellationToken cancellationToken)
    {
        if (!_open.TryGetValue(sessionId, out var open) || (open.UserId != userId && !isAdmin))
            return EndedOrNotFound(sessionId, userId, isAdmin);
        await buffer.FlushAsync(cancellationToken).ConfigureAwait(false);
        await store.CloseAsync(sessionId, SessionEndReason.Stopped, cancellationToken).ConfigureAwait(false);
        End(sessionId, SessionEndReason.Stopped, time.GetUtcNow(), PlaybackSessionChangeKind.Ended);
        return EndedOrNotFound(sessionId, userId, isAdmin);
    }

    public async ValueTask<SessionView?> GetAsync(Guid sessionId, Guid userId, bool isAdmin, CancellationToken cancellationToken)
    {
        // Wie ISessionLiveness: Ist die Aktivität zu alt, schließt die Abfrage die Session selbst (Timeout).
        await CheckAsync(sessionId, cancellationToken).ConfigureAwait(false);
        if (_open.TryGetValue(sessionId, out var open))
            return open.UserId == userId || isAdmin ? View(open, time.GetUtcNow()) : null;
        return EndedOrNotFound(sessionId, userId, isAdmin).Value;
    }

    public async Task<int> CloseIdleAsync(CancellationToken cancellationToken)
    {
        var now = time.GetUtcNow();
        var closed = 0;
        foreach (var open in _open.Values.Where(o => now - o.LastStreamedAt > IdleLimit).ToList())
        {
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
        return [.. _open.Values.OrderBy(o => o.StartedAt).Select(o => Active(o, now))];
    }

    public ActiveSession? Find(Guid sessionId) => _open.TryGetValue(sessionId, out var open) ? Active(open, time.GetUtcNow()) : null;

    private async ValueTask<SessionLiveness> CloseIdleOneAsync(OpenSession open, CancellationToken cancellationToken)
    {
        await store.CloseAsync(open.SessionId, SessionEndReason.Timeout, cancellationToken).ConfigureAwait(false);
        End(open.SessionId, SessionEndReason.Timeout, time.GetUtcNow(), PlaybackSessionChangeKind.Ended);
        var ended = FindEnded(open.SessionId);
        return new SessionLiveness(SessionLivenessState.Ended, open.UserId, ended?.Reason ?? SessionEndReason.Timeout);
    }

    /// <summary>Speicher nachziehen, nachdem die DB die Session beendet hat. Der erste Grund gewinnt.</summary>
    private void End(Guid sessionId, SessionEndReason reason, DateTimeOffset now, PlaybackSessionChangeKind kind)
    {
        if (!_open.TryRemove(sessionId, out var open))
            return;
        _ended.TryAdd(sessionId, new EndedSession(open.UserId, open.ItemId, open.Decision.Mode, reason, now));
        events.Publish(new PlaybackSessionChanged(sessionId, kind, reason));
        events.Publish(new SessionClientEvent(open.UserId, sessionId, open.ItemId, SessionState.Ended, reason));
    }

    private EndedSession? FindEnded(Guid sessionId) =>
        _ended.TryGetValue(sessionId, out var ended) && time.GetUtcNow() - ended.EndedAt <= IdleLimit ? ended : null;

    private PlaybackResult<SessionView> EndedOrNotFound(Guid sessionId, Guid userId, bool isAdmin) =>
        FindEnded(sessionId) is { } ended && (ended.UserId == userId || isAdmin)
            ? PlaybackResult<SessionView>.Ok(new SessionView(sessionId, ended.ItemId, ended.Mode, SessionState.Ended, ended.Reason))
            : PlaybackResult<SessionView>.Fail(404, PlaybackErrors.SessionNotFound, "Session not found.");

    private SessionState StateOf(OpenSession open, DateTimeOffset now)
    {
        var playback = settings.Playback;
        if (open.PausedSince is { } paused && now - paused > TimeSpan.FromMinutes(playback.PausedActiveMinutes))
            return SessionState.Dormant;
        return now - open.LastStreamedAt <= TimeSpan.FromSeconds(playback.ActiveStreamSeconds) ? SessionState.Active : SessionState.Dormant;
    }

    private SessionView View(OpenSession open, DateTimeOffset now) =>
        new(open.SessionId, open.ItemId, open.Decision.Mode, StateOf(open, now), BlockedBy: open.BlockedBy);

    private ActiveSession Active(OpenSession o, DateTimeOffset now) =>
        new(o.SessionId, o.UserId, o.DeviceId, o.ItemId, o.MediaVersionId, o.Decision, o.IsRemote, o.PositionTicks, o.StartedAt,
            o.LastStreamedAt, o.PausedSince, StateOf(o, now));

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
        string? BlockedBy = null);

    /// <summary>Grenzen je User (Stand des letzten <c>decide</c> oder <see cref="ApplyUserLimits"/>, B-1), Welle 0 nur gemerkt.</summary>
    private sealed record UserLimits(int? MaxStreams, int? MaxTranscodes);

    private sealed record EndedSession(Guid UserId, Guid ItemId, PlaybackMode Mode, SessionEndReason Reason, DateTimeOffset EndedAt);
}
