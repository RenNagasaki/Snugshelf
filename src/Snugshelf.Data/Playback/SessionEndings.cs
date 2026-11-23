using Snugshelf.Core.Entities;
using Snugshelf.Core.Playback;

namespace Snugshelf.Data.Playback;

/// <summary>
/// Kanal vom Commit ins Session-Register (D81, B-4), je Kontext (<see cref="SnugshelfDbContext.SessionEndings"/>).
/// Purge- und Merge-Teilnehmer, Löschschritte, <c>IGenerationRaisedStep</c>s, Restore- und <c>housekeeping</c>-Schritte
/// melden hier, was sie mit Sessions in der DB getan haben. Der Aufrufer holt die Meldungen nach dem Commit mit
/// <see cref="Drain"/> und gibt sie an <c>ISessionRegistry.ApplyEnded</c>; bei einem Rollback verwirft er sie.
/// </summary>
public interface ISessionEndings
{
    void Ended(Guid sessionId, SessionEndReason reason);

    void Deleted(Guid sessionId, SessionEndReason? reason = null);

    void Moved(Guid sessionId, Guid itemId);

    /// <summary>Alle Meldungen seit dem letzten Aufruf, je Session die letzte (gelöscht schlägt beendet).</summary>
    IReadOnlyList<SessionEnding> Drain();

    /// <summary>Verwirft alles (Rollback, Wiederholung).</summary>
    void Clear();
}

/// <inheritdoc cref="ISessionEndings"/>
public sealed class SessionEndings : ISessionEndings
{
    private readonly Lock _gate = new();
    private readonly Dictionary<Guid, SessionEnding> _entries = [];

    public void Ended(Guid sessionId, SessionEndReason reason) => Put(new SessionEnding(sessionId, SessionEndingKind.Ended, reason));

    public void Deleted(Guid sessionId, SessionEndReason? reason = null)
    {
        lock (_gate)
        {
            // Ein vorher gemeldetes Ende behält seinen Grund.
            var known = _entries.TryGetValue(sessionId, out var previous) ? previous.Reason : null;
            _entries[sessionId] = new SessionEnding(sessionId, SessionEndingKind.Deleted, reason ?? known);
        }
    }

    public void Moved(Guid sessionId, Guid itemId) => Put(new SessionEnding(sessionId, SessionEndingKind.Moved, ItemId: itemId));

    public IReadOnlyList<SessionEnding> Drain()
    {
        lock (_gate)
        {
            var all = _entries.Values.ToList();
            _entries.Clear();
            return all;
        }
    }

    public void Clear()
    {
        lock (_gate)
            _entries.Clear();
    }

    private void Put(SessionEnding ending)
    {
        lock (_gate)
        {
            if (_entries.TryGetValue(ending.SessionId, out var previous) && previous.Kind == SessionEndingKind.Deleted)
                return;
            _entries[ending.SessionId] = ending;
        }
    }
}
