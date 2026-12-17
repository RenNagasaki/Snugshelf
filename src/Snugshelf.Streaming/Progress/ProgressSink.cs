using System.Collections.Concurrent;
using System.Runtime.ExceptionServices;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Snugshelf.Core.Configuration;
using Snugshelf.Core.Entities;
using Snugshelf.Core.Events;
using Snugshelf.Core.Items;
using Snugshelf.Core.Items.Kinds;
using Snugshelf.Core.Playback;
using Snugshelf.Data;
using Snugshelf.Data.History;
using Snugshelf.Data.Items;

namespace Snugshelf.Streaming.Progress;

/// <summary>
/// Folge eines Fortschritts (Plan <c>m3-progress</c>, D28, D31, D84): Fortsetzen-Punkt in <c>UserItemState</c> direkt je
/// Meldung (kurze Transaktion, gelesen wird vorher ohne Sperre), Anspielen (<c>LastResumedAt</c>, einmal je Session),
/// Gesehen-Schwelle mit höchstens einem <c>PlayEvent(Origin=Session)</c> je Session, danach Events <c>progress</c> und beim
/// Gesehen-Übergang <c>item-state</c> für Item, Staffel und Serie.
/// <list type="bullet">
/// <item>Event on the first report at or past the threshold that has none yet, unless the session started at or past it
/// (start position = session <c>PositionTicks</c> at the first report the sink sees per session, wave 0e D-8, D140) or the user has a <c>Manual</c> event on the item since <c>StartedAt</c> (M-7). A failed write is caught
/// up by the next report.</item>
/// <item>Event als eigener <c>SaveChanges</c> ohne äußere Transaktion. Eine Verletzung des Unique-Index je Session erkennt
/// ein frischer Kontext (<c>AnyAsync</c>), ohne Provider-Typen und ohne Raw SQL.</item>
/// <item>Konflikt an <c>Version</c> oder beim ersten Anlegen (zweiter Tab, <c>PUT /items/{id}/state</c>) → mit frischem
/// Kontext neu, bis zu <see cref="MaxStateAttempts"/> Versuche.</item>
/// </list>
/// Zustand je Session nur im Speicher (Startposition, Anspielen gemeldet, Event erledigt, Laufzeit); nach einem Neustart
/// prüft die DB, ob das Event schon existiert.
/// </summary>
public sealed partial class ProgressSink(
    IDbContextFactory<SnugshelfDbContext> contexts,
    IPlayCountRebuilder rebuilder,
    IEventBus bus,
    IItemKinds kinds,
    SnugshelfSettings settings,
    TimeProvider time,
    ILogger<ProgressSink> logger) : IPlaybackProgressSink
{
    private readonly ConcurrentDictionary<Guid, SessionMemory> _sessions = new();
    private long _lastPruneTicks;

    /// <summary>Versuche für <c>UserItemState</c> bei Konflikten (letzter Schreiber gewinnt).</summary>
    private const int MaxStateAttempts = 5;

    private PlaybackSettings Playback => settings.Playback;

    /// <summary>Laufzeit und Eltern des Items einer Session (für Schwelle und <c>item-state</c>).</summary>
    private sealed record ItemInfo(Guid? VersionId, TimeSpan? Runtime, IReadOnlyList<Guid> Containers, bool NoProgress, bool FromChannel);

    private sealed class SessionMemory
    {
        public readonly Lock Gate = new();
        public long? StartPosition;
        public bool Resumed;
        public bool EventDone;
        /// <summary>Event geschrieben, <c>Watched</c> noch nicht (scheitert das Speichern, holt die nächste Meldung es nach).</summary>
        public bool WatchedPending;
        public ItemInfo? Info;
        public DateTimeOffset Seen;
    }

    public async Task OnProgressAsync(PlaybackProgress progress, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(progress);
        var now = time.GetUtcNow();
        Prune(now);
        var memory = _sessions.GetOrAdd(progress.SessionId, _ => new SessionMemory());
        lock (memory.Gate)
            memory.Seen = now;

        var info = memory.Info;
        if (info is null || info.VersionId != progress.MediaVersionId)
        {
            info = await LoadInfoAsync(progress, cancellationToken).ConfigureAwait(false);
            memory.Info = info;
        }
        if (info.NoProgress)
        {
            // A kind without the progress flag (a clip) is never watched and has no resume point (LIVE_TV "Sessions and history").
            bus.Publish(new ProgressClientEvent(progress.UserId, progress.SessionId, progress.ItemId, progress.PositionTicks, progress.Paused, false));
            if (progress.Stopped)
                _sessions.TryRemove(progress.SessionId, out _);
            return;
        }
        var threshold = ProgressRules.ThresholdTicks(Playback, info.Runtime);

        if (ProgressRules.Reached(threshold, progress.PositionTicks) && !memory.EventDone)
            await TryCreateEventAsync(progress, memory, info, now).ConfigureAwait(false);

        var created = memory.WatchedPending;
        var stored = await WriteStateAsync(progress, memory, info, threshold, created, now, cancellationToken).ConfigureAwait(false);
        if (created)
            memory.WatchedPending = false;

        bus.Publish(new ProgressClientEvent(progress.UserId, progress.SessionId, progress.ItemId, stored.PositionTicks, progress.Paused, stored.Watched));
        if (created)
            bus.Publish(new ItemStateChangedEvent(progress.UserId, [progress.ItemId, .. info.Containers]));
        if (progress.Stopped)
            _sessions.TryRemove(progress.SessionId, out _);
    }

    private async Task<ItemInfo> LoadInfoAsync(PlaybackProgress progress, CancellationToken cancellationToken)
    {
        await using var db = await contexts.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        // Die Session ist schon über decide geprüft: Laufzeit und Eltern lesen ohne Bibliotheks- und Altersgrenze.
        var visible = db.VisibleItemsFor(ItemViewer.Admin(progress.UserId));
        var item = await visible.Where(i => i.Id == progress.ItemId).Select(i => new { i.Runtime, i.ParentId, i.Kind })
            .FirstOrDefaultAsync(cancellationToken).ConfigureAwait(false);
        TimeSpan? versionRuntime = null;
        if (progress.MediaVersionId is { } versionId)
            versionRuntime = await db.MediaVersions.AsNoTracking().Where(v => v.Id == versionId).Select(v => v.Runtime)
                .FirstOrDefaultAsync(cancellationToken).ConfigureAwait(false);
        var containers = new List<Guid>();
        if (item?.ParentId is { } seasonId)
        {
            containers.Add(seasonId);
            var showId = await visible.Where(s => s.Id == seasonId).Select(s => s.ParentId).FirstOrDefaultAsync(cancellationToken).ConfigureAwait(false);
            if (showId is { } show)
                containers.Add(show);
        }
        // Stitch and live HLS sessions both carry their channel (LIVE_TV "Progress of channel sessions").
        var sessionId = progress.SessionId;
        var fromChannel = await db.PlaybackSessions.AsNoTracking().AnyAsync(s => s.Id == sessionId && s.ChannelId != null, cancellationToken)
            .ConfigureAwait(false);
        // Laufzeit der abgespielten Version zuerst (ein Director's Cut ist länger als die TMDB-Laufzeit), sonst die des Items.
        return new ItemInfo(progress.MediaVersionId, versionRuntime ?? item?.Runtime, containers,
            item is not null && !kinds.Has(item.Kind, ItemKindFlags.Progress), fromChannel);
    }

    /// <summary>
    /// Legt das Gesehen-Event an, wenn die Regeln es erlauben, und merkt <see cref="SessionMemory.WatchedPending"/> nur, wenn
    /// diese Meldung es geschrieben hat. Mit <see cref="CancellationToken.None"/>: ein abgebrochener <c>pagehide</c>-Request
    /// schreibt nichts halb.
    /// </summary>
    private async Task TryCreateEventAsync(PlaybackProgress progress, SessionMemory memory, ItemInfo info, DateTimeOffset now)
    {
        var none = CancellationToken.None;
        ExceptionDispatchInfo failure;
        await using (var db = await contexts.CreateDbContextAsync(none).ConfigureAwait(false))
        {
            var start = await StartPositionAsync(db, progress, memory, none).ConfigureAwait(false);
            if (ProgressRules.Reached(ProgressRules.ThresholdTicks(Playback, info.Runtime), start))
            {
                // Started at or past the threshold (resume or channel tune-in): this session never crosses it.
                memory.EventDone = true;
                return;
            }
            var sessionId = progress.SessionId;
            var startedAt = await db.PlaybackSessions.AsNoTracking().Where(s => s.Id == sessionId).Select(s => (DateTimeOffset?)s.StartedAt)
                .FirstOrDefaultAsync(none).ConfigureAwait(false);
            if (startedAt is not { } started)
                return;
            if (await db.PlayEvents.AnyAsync(e => e.PlaybackSessionId == sessionId, none).ConfigureAwait(false)
                || await db.PlayEvents.AnyAsync(e => e.UserId == progress.UserId && e.ItemId == progress.ItemId
                    && e.Origin == PlayOrigin.Manual && e.PlayedAt >= started, none).ConfigureAwait(false))
            {
                memory.EventDone = true;
                return;
            }
            db.PlayEvents.Add(new PlayEvent
            {
                UserId = progress.UserId, ItemId = progress.ItemId, PlayedAt = now, Origin = PlayOrigin.Session,
                PlaybackSessionId = sessionId, DurationTicks = info.Runtime?.Ticks,
            });
            try
            {
                await db.SaveChangesAsync(none).ConfigureAwait(false);
                memory.EventDone = true;
                memory.WatchedPending = true;
                return;
            }
            catch (DbUpdateException exception)
            {
                // Eine gleichzeitige Meldung derselben Session war schneller (Unique-Index je Session)? Sonst weiterwerfen.
                failure = ExceptionDispatchInfo.Capture(exception);
            }
        }
        await using (var fresh = await contexts.CreateDbContextAsync(none).ConfigureAwait(false))
        {
            if (!await fresh.PlayEvents.AnyAsync(e => e.PlaybackSessionId == progress.SessionId, none).ConfigureAwait(false))
                failure.Throw();
        }
        LogConcurrentEvent(progress.SessionId);
        memory.EventDone = true;
    }

    /// <summary>
    /// Start position of the session (D-8, D140): the session's <c>PositionTicks</c>, read once at the first report the
    /// sink sees for the session. The session row holds the decide's start until the first flush, after a restart or
    /// prune the last flushed position. The stored resume point does not count: below the threshold it cannot change the
    /// outcome, at or past it only the history import writes it, and a restart from 0 must still count.
    /// </summary>
    private static async Task<long> StartPositionAsync(SnugshelfDbContext db, PlaybackProgress progress, SessionMemory memory, CancellationToken cancellationToken)
    {
        if (memory.StartPosition is { } known)
            return known;
        var sessionId = progress.SessionId;
        var session = await db.PlaybackSessions.AsNoTracking().Where(s => s.Id == sessionId).Select(s => s.PositionTicks)
            .FirstOrDefaultAsync(cancellationToken).ConfigureAwait(false);
        lock (memory.Gate)
            memory.StartPosition ??= session;
        return memory.StartPosition.Value;
    }

    private sealed record Stored(long PositionTicks, bool Watched);

    private async Task<Stored> WriteStateAsync(PlaybackProgress progress, SessionMemory memory, ItemInfo info, long? threshold, bool created, DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        // Gesehen und Neuaufbau nie halb: ohne den Token des Requests.
        var token = created ? CancellationToken.None : cancellationToken;
        var position = ProgressRules.StoredPosition(Playback, threshold, progress.PositionTicks);
        for (var attempt = 1; ; attempt++)
        {
            try
            {
                await using var db = await contexts.CreateDbContextAsync(token).ConfigureAwait(false);
                var row = await db.UserItemStates.FirstOrDefaultAsync(s => s.UserId == progress.UserId && s.ItemId == progress.ItemId, token)
                    .ConfigureAwait(false);
                await StartPositionAsync(db, progress, memory, token).ConfigureAwait(false);
                if (info.FromChannel && row is { Watched: true })
                    return await KeepWatchedAsync(db, row, progress, created, token).ConfigureAwait(false);
                var resumed = !memory.Resumed && ProgressRules.IsResume(Playback, progress.PositionTicks);
                var keepPosition = info.FromChannel && !created && row is not null && !ProgressRules.ChannelMovesPosition(row.PositionTicks, position);
                if (row is null)
                {
                    if (position == 0 && !resumed && !created)
                        return new Stored(0, false);
                    row = new UserItemState { UserId = progress.UserId, ItemId = progress.ItemId };
                    db.UserItemStates.Add(row);
                }
                if (!keepPosition)
                    row.PositionTicks = created ? 0 : position;
                if (created)
                {
                    row.Watched = true;
                    row.WatchedChangedAt = now;
                }
                if (resumed)
                    row.LastResumedAt = now;
                if (created || resumed)
                    await rebuilder.RebuildAsync(db, [progress.UserId], [progress.ItemId], token).ConfigureAwait(false);
                await db.SaveChangesAsync(token).ConfigureAwait(false);
                if (resumed)
                    memory.Resumed = true;
                return new Stored(row.PositionTicks, row.Watched);
            }
            catch (DbUpdateException) when (attempt < MaxStateAttempts)
            {
                // Mehrere Meldungen, ein zweiter Tab oder PUT /items/{id}/state an derselben Zeile: frisch lesen. Bei n
                // gleichzeitigen Schreibern kann ein Versuch n − 1 Mal verlieren (verify 2026-11-23: 4 parallele Meldungen,
                // der zweite Versuch scheiterte unter Postgres), deshalb mehr als eine Wiederholung.
            }
        }
    }

    /// <summary>
    /// Channel session on a watched item (D155 (l)): position, watched state and resume time stay as they are. A watched
    /// event of the session (D140 unchanged) only rebuilds the play count.
    /// </summary>
    private async Task<Stored> KeepWatchedAsync(SnugshelfDbContext db, UserItemState row, PlaybackProgress progress, bool created, CancellationToken token)
    {
        if (created)
        {
            await rebuilder.RebuildAsync(db, [progress.UserId], [progress.ItemId], token).ConfigureAwait(false);
            await db.SaveChangesAsync(token).ConfigureAwait(false);
        }
        return new Stored(row.PositionTicks, row.Watched);
    }

    /// <summary>Vergisst Sessions ohne Meldung seit <c>Playback:StreamIdleHours</c> (beendet ohne Stopp, Timeout).</summary>
    private void Prune(DateTimeOffset now)
    {
        var last = Interlocked.Read(ref _lastPruneTicks);
        if (now.UtcTicks - last < TimeSpan.TicksPerMinute * 10 || Interlocked.CompareExchange(ref _lastPruneTicks, now.UtcTicks, last) != last)
            return;
        var limit = now - TimeSpan.FromHours(Playback.StreamIdleHours);
        foreach (var (id, memory) in _sessions)
        {
            if (memory.Seen < limit)
                _sessions.TryRemove(id, out _);
        }
    }

    [LoggerMessage(Level = LogLevel.Debug, Message = "Watched event of session {SessionId} was written by a concurrent report.")]
    private partial void LogConcurrentEvent(Guid sessionId);
}
