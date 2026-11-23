using Snugshelf.Core.Entities;

namespace Snugshelf.Core.Playback;

/// <summary>
/// <c>POST /playback/decide</c> (PLAYBACK, D81). Ohne <see cref="MediaVersionId"/> wählt der Server die Version, mit
/// <see cref="SessionId"/> ersetzt er Entscheidung und URLs dieser Session (Spur- oder Qualitätswechsel, frische URLs).
/// <see cref="AudioStreamId"/>/<see cref="SubtitleStreamId"/> sind eine ausdrückliche Wahl, bei Episoden wird sie für die
/// Serie gemerkt. <see cref="MaxBitrate"/> in bit/s, zusätzlich zum Profil.
/// </summary>
public sealed record DecideRequest(
    Guid ItemId,
    DeviceProfile DeviceProfile,
    Guid? MediaVersionId = null,
    Guid? SessionId = null,
    long? PositionTicks = null,
    Guid? AudioStreamId = null,
    Guid? SubtitleStreamId = null,
    long? MaxBitrate = null);

/// <summary>
/// Antwort von <c>decide</c>: Session, Modus samt Begründungen (<see cref="PlaybackReasons"/>), signierte Stream-URL und
/// Untertitel-URLs (relativ zur Basis, gültig solange die Session lebt, D17).
/// </summary>
public sealed record DecideResponse(
    Guid SessionId,
    PlaybackMode Mode,
    IReadOnlyList<string> Reasons,
    string StreamUrl,
    IReadOnlyList<SubtitleTrack> Subtitles,
    long StartPositionTicks);

/// <summary>Ein Text-Untertitel als WebVTT. <see cref="Language"/> als BCP 47 (für <c>srclang</c>), leer wenn unbekannt.</summary>
public sealed record SubtitleTrack(Guid StreamId, string? Language, string Url, bool Forced);

/// <summary><c>POST /sessions/{id}/progress</c> alle 10 s, bei Pause, Seek und Stop (PLAYBACK „Fortschritt“).</summary>
public sealed record ProgressRequest(long PositionTicks, bool Paused);

/// <summary>Eine offene Session auf der Admin-Seite „Aktivität“ (<c>GET /activity</c>). Keine Client-IP (D80).</summary>
public sealed record ActivityView(
    Guid SessionId,
    Guid UserId,
    Guid DeviceId,
    Guid ItemId,
    PlaybackMode Mode,
    IReadOnlyList<string> Reasons,
    SessionState State,
    bool IsRemote,
    long PositionTicks,
    bool Paused,
    DateTimeOffset StartedAt,
    DateTimeOffset LastStreamedAt)
{
    public static ActivityView From(ActiveSession session)
    {
        ArgumentNullException.ThrowIfNull(session);
        return new(session.SessionId, session.UserId, session.DeviceId, session.ItemId, session.Decision.Mode, session.Decision.Reasons,
            session.State, session.IsRemote, session.PositionTicks, session.PausedSince is not null, session.StartedAt, session.LastStreamedAt);
    }
}

/// <summary>
/// <c>GET /system/transcoding</c>: Fähigkeiten (Selbsttest), laufende Prozesse und Platz unter <c>/transcode</c>
/// (<c>Transcode:MaxSizeGb</c>, D81 H-7). <see cref="MaxSizeBytes"/> leer = 80 % des Dateisystems.
/// </summary>
public sealed record TranscodingStatus(
    string Hardware,
    IReadOnlyList<string> VideoEncoders,
    bool HardwareAvailable,
    int Processes,
    long UsedBytes,
    long? MaxSizeBytes);
