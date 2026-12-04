using System.Collections.Concurrent;
using Microsoft.EntityFrameworkCore;
using Snugshelf.Core.Entities;
using Snugshelf.Core.LiveTv;
using Snugshelf.Core.Playback;
using Snugshelf.Data;
using Snugshelf.Streaming.Sessions;

namespace Snugshelf.Streaming.LiveTv.Runs;

/// <summary>
/// What the viewer side knows about a live HLS viewer: user, channel, device, run profile (<c>null</c> when the viewer was
/// only found in the database), its open session (<c>null</c> once ended) and its newest session.
/// </summary>
public sealed record LiveViewer(Guid ViewerId, Guid UserId, Guid ChannelId, Guid DeviceId, string? Profile, Guid? SessionId, Guid LastSessionId);

/// <summary>
/// <see cref="ILiveSessions"/> on <see cref="ISessionTransitions"/> (work package Scope 5, plan D-5): a live viewer holds a
/// <c>Live</c> session with <c>Mode = Live</c> (or <c>Transcode</c> during a timeshift), <c>ChannelId</c> and its
/// <c>ViewerId</c>, for the item of its program. <c>PositionTicks</c> is always an item position, so the start-position
/// rule of the progress sink works on it. Per viewer in memory: run profile, current program, the last content program
/// with its ended session, a joining mark and a lock held around read, advance and write. A viewer not in memory is
/// resolved from the database (newest <c>PlaybackSession</c> with that <c>ViewerId</c>). Limits come from the user row
/// like <c>decide</c>, also at an advance, because every open stores the limits it is given.
/// </summary>
public sealed class LiveSessions(
    IDbContextFactory<SnugshelfDbContext> contexts,
    ISessionTransitions transitions,
    ISessionRegistry registry,
    LiveProfiles profiles,
    TimeProvider time) : ILiveSessions
{
    /// <summary>A viewer without an open session is forgotten this long after its last use; the database still knows it.</summary>
    private static readonly TimeSpan ForgetAfter = TimeSpan.FromHours(1);

    private static readonly PlaybackDecision LiveDecision = new(PlaybackMode.Live, [], null, null, null, false);

    private readonly ConcurrentDictionary<Guid, LiveViewerState> _viewers = new();

    public async Task<PlaybackResult<LiveSessionStarted>> StartAsync(LiveSessionStart start, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(start);
        string? profile;
        LiveProgram? program;
        await using (var db = await contexts.CreateDbContextAsync(cancellationToken).ConfigureAwait(false))
        {
            var channel = await db.Channels.AsNoTracking().Where(c => c.Id == start.ChannelId)
                .Select(c => new { c.ProfileKey, c.LowProfileKey }).SingleOrDefaultAsync(cancellationToken).ConfigureAwait(false);
            profile = channel is null ? null : profiles.Resolve(null, channel.ProfileKey, channel.LowProfileKey, null).Value;
            program = await LivePrograms.AtAsync(db, start.ChannelId, time.GetUtcNow(), cancellationToken).ConfigureAwait(false);
        }
        return await StartViewerAsync(start, profile, program, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Opens the session of a new viewer of <paramref name="program"/> on the run of <paramref name="profile"/>.</summary>
    public async Task<PlaybackResult<LiveSessionStarted>> StartViewerAsync(LiveSessionStart start, string? profile, LiveProgram? program,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(start);
        Forget();
        var viewerId = Guid.CreateVersion7();
        var (userMaxStreams, maxTranscodes, _) = await LimitsAsync(start.UserId, cancellationToken).ConfigureAwait(false);
        var maxStreams = start.MaxStreams ?? userMaxStreams;
        var open = new SessionOpen(
            new PlaybackStart(start.UserId, start.DeviceId, start.ItemId, start.MediaVersionId, LiveDecision, start.IsRemote, start.PositionTicks,
                null, maxStreams, maxTranscodes),
            PlaybackSessionRole.Live, SessionReplacement.Device, start.ChannelId, viewerId);
        var opened = await transitions.OpenAsync(open, cancellationToken).ConfigureAwait(false);
        if (opened.Value is not { } session)
            return PlaybackResult<LiveSessionStarted>.Fail(opened.Failure!);
        _viewers[viewerId] = new LiveViewerState(viewerId, start.UserId, start.ChannelId, start.DeviceId, profile, session.SessionId, time.GetUtcNow())
        {
            Current = program,
        };
        return PlaybackResult<LiveSessionStarted>.Ok(new LiveSessionStarted(session.SessionId, viewerId));
    }

    public async Task<PlaybackResult<LiveSessionStarted>> AdvanceAsync(LiveSessionAdvance advance, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(advance);
        if (transitions.FindByViewer(advance.ViewerId) is not { } current || registry.Find(current) is not { } active
            || await StateAsync(advance.ViewerId, cancellationToken).ConfigureAwait(false) is not { } state)
            return SessionNotFound<LiveSessionStarted>();
        var (maxStreams, maxTranscodes, _) = await LimitsAsync(active.UserId, cancellationToken).ConfigureAwait(false);
        var open = new SessionOpen(
            new PlaybackStart(active.UserId, active.DeviceId, advance.ItemId, advance.MediaVersionId, active.Decision, active.IsRemote,
                advance.PositionTicks, null, maxStreams, maxTranscodes),
            PlaybackSessionRole.Live, SessionReplacement.Advance, state.ChannelId, advance.ViewerId, current);
        var opened = await transitions.OpenAsync(open, cancellationToken).ConfigureAwait(false);
        if (opened.Value is not { } session)
            return PlaybackResult<LiveSessionStarted>.Fail(opened.Failure!);
        state.LastSessionId = session.SessionId;
        return PlaybackResult<LiveSessionStarted>.Ok(new LiveSessionStarted(session.SessionId, advance.ViewerId));
    }

    public async Task<PlaybackResult<LiveSessionStarted>> SetModeAsync(LiveSessionMode change, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(change);
        if (transitions.FindByViewer(change.ViewerId) is not { } current)
            return SessionNotFound<LiveSessionStarted>();
        var changed = await transitions.SetModeAsync(current, change.Mode, change.MaxTranscodes, cancellationToken).ConfigureAwait(false);
        return changed.Value is { } session
            ? PlaybackResult<LiveSessionStarted>.Ok(new LiveSessionStarted(session.SessionId, change.ViewerId))
            : PlaybackResult<LiveSessionStarted>.Fail(changed.Failure!);
    }

    public ValueTask<Guid?> ResolveViewerAsync(Guid viewerId, CancellationToken cancellationToken) =>
        ValueTask.FromResult(transitions.FindByViewer(viewerId));

    /// <summary>The viewer from memory, else from the database; <c>null</c> for an unknown viewer id.</summary>
    public async ValueTask<LiveViewer?> FindAsync(Guid viewerId, CancellationToken cancellationToken) =>
        await StateAsync(viewerId, cancellationToken).ConfigureAwait(false) is { } state ? state.View(transitions.FindByViewer(viewerId)) : null;

    /// <summary>True while the viewer goes back from a timeshift to the shared stream: the run must keep counting it.</summary>
    public bool IsJoining(Guid viewerId) => _viewers.TryGetValue(viewerId, out var state) && state.Joining;

    /// <summary>The viewer of the device's open live session, or <c>null</c>; only viewers in memory, so none after a restart.</summary>
    public LiveViewer? OpenViewerOfDevice(Guid deviceId)
    {
        foreach (var state in _viewers.Values)
        {
            if (state.DeviceId == deviceId && transitions.FindByViewer(state.ViewerId) is { } open)
                return state.View(open);
        }
        return null;
    }

    /// <summary>True when the viewer tuned in through IPTV (<see cref="LiveIptvTuneIn"/>).</summary>
    public bool IsIptv(Guid viewerId) => _viewers.TryGetValue(viewerId, out var state) && state.Iptv;

    /// <summary>
    /// True while the viewer's open session is on the shared stream (mode <c>Live</c>) and the viewer is not joining back
    /// from a timeshift, the only state an IPTV tune-in reuses.
    /// </summary>
    public bool IsOnSharedStream(Guid viewerId) =>
        _viewers.TryGetValue(viewerId, out var state) && !state.Joining && transitions.FindByViewer(viewerId) is { } open
        && registry.Find(open)?.Decision.Mode == PlaybackMode.Live;

    /// <summary>
    /// True when another viewer than <paramref name="exceptViewerId"/> still counts for the run of the channel and profile:
    /// an open session in mode <c>Live</c>, or joining back from a timeshift.
    /// </summary>
    public bool HasCountingViewer(Guid channelId, string profile, Guid exceptViewerId)
    {
        foreach (var state in _viewers.Values)
        {
            if (state.ViewerId == exceptViewerId || state.ChannelId != channelId || !string.Equals(state.Profile, profile, StringComparison.Ordinal)
                || transitions.FindByViewer(state.ViewerId) is not { } open)
                continue;
            if (state.Joining || registry.Find(open)?.Decision.Mode == PlaybackMode.Live)
                return true;
        }
        return false;
    }

    internal void MarkIptv(Guid viewerId)
    {
        if (_viewers.TryGetValue(viewerId, out var state))
            state.Iptv = true;
    }

    /// <summary>
    /// The answer of a viewer route: the open session's view, else the newest session's (ended, with its reason), else
    /// 404 <see cref="PlaybackErrors.SessionNotFound"/>.
    /// </summary>
    public async Task<PlaybackResult<SessionView>> ViewAsync(LiveViewer viewer, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(viewer);
        var id = viewer.SessionId ?? viewer.LastSessionId;
        if (await registry.GetAsync(id, viewer.UserId, isAdmin: false, cancellationToken).ConfigureAwait(false) is { } view)
            return PlaybackResult<SessionView>.Ok(view);
        await using var db = await contexts.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        var row = await db.PlaybackSessions.AsNoTracking().Where(s => s.Id == id && s.UserId == viewer.UserId)
            .Select(s => new { s.ItemId, s.Mode, s.EndReason }).SingleOrDefaultAsync(cancellationToken).ConfigureAwait(false);
        return row is null
            ? SessionNotFound<SessionView>()
            : PlaybackResult<SessionView>.Ok(new SessionView(id, row.ItemId, row.Mode, SessionState.Ended, row.EndReason ?? SessionEndReason.Revoked));
    }

    /// <summary><c>MaxStreams</c>, <c>MaxTranscodes</c> and <c>MaxRemoteBitrate</c> of the user row.</summary>
    public async Task<(int? MaxStreams, int? MaxTranscodes, long? MaxRemoteBitrate)> LimitsAsync(Guid userId, CancellationToken cancellationToken)
    {
        await using var db = await contexts.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        var user = await db.Users.AsNoTracking().Where(u => u.Id == userId)
            .Select(u => new { u.MaxStreams, u.MaxTranscodes, u.MaxRemoteBitrate }).SingleOrDefaultAsync(cancellationToken).ConfigureAwait(false);
        return (user?.MaxStreams, user?.MaxTranscodes, user?.MaxRemoteBitrate);
    }

    /// <summary>The state of a viewer for the other viewer classes, loaded from the database when it is not in memory.</summary>
    internal async ValueTask<LiveViewerState?> StateAsync(Guid viewerId, CancellationToken cancellationToken)
    {
        if (_viewers.TryGetValue(viewerId, out var known))
        {
            known.LastUsed = time.GetUtcNow();
            return known;
        }
        await using var db = await contexts.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        var row = await db.PlaybackSessions.AsNoTracking().Where(s => s.ViewerId == viewerId && s.ChannelId != null)
            .OrderByDescending(s => s.StartedAt).ThenByDescending(s => s.Id)
            .Select(s => new { s.Id, s.UserId, s.DeviceId, ChannelId = s.ChannelId!.Value }).FirstOrDefaultAsync(cancellationToken).ConfigureAwait(false);
        if (row is null)
            return null;
        var loaded = new LiveViewerState(viewerId, row.UserId, row.ChannelId, row.DeviceId, null, row.Id, time.GetUtcNow());
        return _viewers.GetOrAdd(viewerId, loaded);
    }

    private void Forget()
    {
        var before = time.GetUtcNow() - ForgetAfter;
        foreach (var (id, state) in _viewers)
        {
            if (state.LastUsed < before && !state.Joining && state.Gate.CurrentCount == 1 && transitions.FindByViewer(id) is null)
                _viewers.TryRemove(new KeyValuePair<Guid, LiveViewerState>(id, state));
        }
    }

    private static PlaybackResult<T> SessionNotFound<T>() =>
        PlaybackResult<T>.Fail(404, PlaybackErrors.SessionNotFound, "Session not found.");
}

/// <summary>
/// Memory of one viewer. Change <see cref="Current"/> and the last content program only under <see cref="Gate"/>; fillers
/// never become the last content program.
/// </summary>
internal sealed class LiveViewerState(Guid viewerId, Guid userId, Guid channelId, Guid deviceId, string? profile, Guid lastSessionId, DateTimeOffset lastUsed)
{
    public Guid ViewerId => viewerId;

    public Guid UserId => userId;

    public Guid ChannelId => channelId;

    public Guid DeviceId => deviceId;

    public string? Profile => profile;

    public SemaphoreSlim Gate { get; } = new(1, 1);

    /// <summary>The program of the viewer's current session; <c>null</c> for a viewer found only in the database.</summary>
    public LiveProgram? Current { get; set; }

    public LiveProgram? LastContent { get; set; }

    public Guid? LastContentSessionId { get; set; }

    public Guid? LastContentVersionId { get; set; }

    public Guid LastSessionId { get; set; } = lastSessionId;

    public DateTimeOffset LastUsed { get; set; } = lastUsed;

    public bool Joining { get; set; }

    /// <summary>Tuned in through IPTV: stream requests use the key's non-admin view and segments derive progress.</summary>
    public bool Iptv { get; set; }

    /// <summary>Schedule-clock time of the last server-derived progress of an IPTV viewer (10 s throttle).</summary>
    public DateTimeOffset? LastServerProgressAt { get; set; }

    public LiveViewer View(Guid? openSessionId) => new(viewerId, userId, channelId, deviceId, profile, openSessionId, openSessionId ?? LastSessionId);
}
