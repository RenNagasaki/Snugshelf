using Snugshelf.Core.Entities;
using Snugshelf.Data;
using Snugshelf.Data.Lifecycle;
using Snugshelf.Data.Playback;

namespace Snugshelf.Streaming.Sessions;

/// <summary>
/// Folge einer neuen Generation oder eines widerrufenen Devices (D41, D56, M-8): schließt die offenen Sessions im
/// <see cref="RevocationScope"/> mit <see cref="SessionEndReason.Revoked"/> (User, Device oder alle, außer
/// <see cref="RevocationScope.ExceptDeviceId"/>). Nur Data-Abhängigkeiten, läuft in Host und CLI (<c>keys rotate --now</c>);
/// die Meldung ans Register geht über <c>db.SessionEndings</c> nach dem Commit des Aufrufers.
/// </summary>
public sealed class SessionRevocationStep(TimeProvider time) : IGenerationRaisedStep
{
    public string Name => "sessions";

    public Task ApplyAsync(SnugshelfDbContext db, RevocationScope scope, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(db);
        ArgumentNullException.ThrowIfNull(scope);
        IQueryable<PlaybackSession> sessions = db.PlaybackSessions;
        if (!scope.AllUsers)
        {
            if (scope.DeviceId is { } deviceId)
                sessions = sessions.Where(s => s.DeviceId == deviceId);
            else if (scope.UserId is { } userId)
                sessions = sessions.Where(s => s.UserId == userId);
            else
                return Task.CompletedTask;
        }
        if (scope.ExceptDeviceId is { } except)
            sessions = sessions.Where(s => s.DeviceId != except);
        return PlaybackSessionCleanup.CloseOpenAsync(db, sessions, SessionEndReason.Revoked, time.GetUtcNow(), cancellationToken);
    }
}
