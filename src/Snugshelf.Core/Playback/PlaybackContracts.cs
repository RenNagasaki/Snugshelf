using Snugshelf.Core.Entities;

namespace Snugshelf.Core.Playback;

/// <summary>
/// Fehlercodes der Wiedergabe (D81, N-1): nur <c>playback.*</c>, dazu <c>item.in_use</c> der Purge-Teilnehmer. Texte in
/// der WebUI unter <c>errors.playback.*</c> (<c>player.json</c>). Ein ungültiges oder fremd signiertes <c>st</c> bleibt
/// <c>media.token_invalid</c> wie bei Bildern.
/// </summary>
public static class PlaybackErrors
{
    /// <summary>429: <c>MaxStreams</c>, <c>MaxTranscodes</c> oder <c>Playback:ServerMaxTranscodes</c> erreicht (D30).</summary>
    public const string LimitReached = "playback.limit_reached";

    /// <summary>409: <c>decide</c> mit <c>sessionId</c> einer beendeten, fremden oder anderen Session (PLAYBACK „Wechsel“).</summary>
    public const string SessionNotReplaceable = "playback.session_not_replaceable";

    /// <summary>409: zwei gleichzeitige Starts desselben Devices, auch nach einer Wiederholung (D81, H-4).</summary>
    public const string SessionConflict = "playback.session_conflict";

    /// <summary>429: <c>Transcode:MaxSizeGb</c> erreicht, kein neuer FFmpeg-Prozess (D81, H-7).</summary>
    public const string TranscodeSpace = "playback.transcode_space";

    /// <summary>404: keine Session mit dieser Id für diesen User.</summary>
    public const string SessionNotFound = "playback.session_not_found";

    /// <summary>401 eines Medien-Requests: die Session ist beendet (Grund über <c>GET /sessions/{id}</c>).</summary>
    public const string SessionEnded = "playback.session_ended";

    /// <summary>403 eines Medien-Requests: Datei oder Spur gehört nicht zur Version der Session.</summary>
    public const string NotInSession = "playback.not_in_session";

    /// <summary>404: die Version gehört nicht zum Item oder ist ein Grabstein.</summary>
    public const string VersionNotFound = "playback.version_not_found";

    /// <summary>400: die gewünschte Audio- oder Untertitelspur gehört nicht zur Version.</summary>
    public const string StreamNotFound = "playback.stream_not_found";

    /// <summary>409: das Item hat keine abspielbare Version (Serie, Staffel, nur fehlende Dateien).</summary>
    public const string NotPlayable = "playback.not_playable";

    /// <summary>400: Geräteprofil mit Werten außerhalb des Vokabulars (<see cref="DeviceProfile.Validate"/>).</summary>
    public const string ProfileInvalid = "playback.profile_invalid";

    /// <summary>409: ein Teil der mehrteiligen Version fehlt (D88), abgespielt wird nur vollständig.</summary>
    public const string PartsUnavailable = "playback.parts_unavailable";

    /// <summary>409: die Teile der Version haben nicht dieselben Spuren (Art und Codec je Index, D88).</summary>
    public const string PartsIncompatible = "playback.parts_incompatible";

    /// <summary>409: <c>decide</c> with <c>preloadFor</c> of an unknown, ended or another device's session (LIVE_TV, D136).</summary>
    public const string PreloadInvalid = "playback.preload_invalid";

    /// <summary>400: <c>decide</c> with <c>fallback</c> but without <c>sessionId</c>, or with <c>channelId</c> or <c>preloadFor</c> (D157 (10)).</summary>
    public const string FallbackInvalid = "playback.fallback_invalid";

    public static IReadOnlyList<string> All { get; } =
    [
        LimitReached, SessionNotReplaceable, SessionConflict, TranscodeSpace, SessionNotFound, SessionEnded, NotInSession,
        VersionNotFound, StreamNotFound, NotPlayable, ProfileInvalid, PartsUnavailable, PartsIncompatible, PreloadInvalid,
        FallbackInvalid,
    ];
}

/// <summary>
/// Pfade der Medien-URLs, die einzige Stelle für ihre Form (relativ zur Basis wie Bild-URLs). <c>/files</c> und
/// <c>/subtitles</c> tragen <c>st</c> als Query, <c>/stream</c> als Pfadsegment (relative URIs in Playlists, PLAYBACK).
/// <c>/stream</c> also carries the revision of the stream-relevant decision, so every stream change gives new URLs and
/// no HTTP cache serves segments of the previous decision.
/// </summary>
public static class MediaPaths
{
    public static string File(Guid fileId, string token) => $"api/v1/files/{fileId}?st={Uri.EscapeDataString(token)}";

    public static string Subtitle(Guid streamId, string token) => $"api/v1/subtitles/{streamId}.vtt?st={Uri.EscapeDataString(token)}";

    public static string SubtitleAss(Guid streamId, string token) => $"api/v1/subtitles/{streamId}.ass?st={Uri.EscapeDataString(token)}";

    public static string SubtitleInfo(Guid streamId, string token) => $"api/v1/subtitles/{streamId}/info?st={Uri.EscapeDataString(token)}";

    public static string SubtitleFont(Guid streamId, string hash, string token) =>
        $"api/v1/subtitles/{streamId}/fonts/{hash}?st={Uri.EscapeDataString(token)}";

    public static string Stream(Guid sessionId, string token, string revision, string path) =>
        $"api/v1/stream/{sessionId}/{Uri.EscapeDataString(token)}/{revision}/{path}";
}

/// <summary>
/// Entscheidung Direct Play, Remux oder Transcode (PLAYBACK „Entscheidungs-Engine“, D81). Rein rechnend, ohne DB: alle
/// Eingaben lädt <c>DecideFlow</c> vorher (<see cref="PlaybackContext"/>). Umsetzung <c>m3-direct</c>, Welle 0 immer Direct Play.
/// </summary>
public interface IPlaybackDecider
{
    PlaybackDecision Decide(PlaybackDecisionInput input);

    /// <summary>
    /// Was nach einer ausdrücklichen Wahl (Audio- oder Untertitelspur im Request, <see cref="PlaybackDecisionInput.SubtitleOff"/>)
    /// einer Episode an die Serie geht, oder <c>null</c>. Die Regel „wann“ gehört dem Decider (<c>m3-direct</c>),
    /// <c>DecideFlow</c> schreibt nur (Welle 0b, H-6).
    /// </summary>
    ShowPrefsChange? ShowPrefsFor(PlaybackDecisionInput input, PlaybackDecision decision);
}

/// <summary>
/// Platz unter <c>/transcode</c> vor einer Remux- oder Transcode-Session (<c>Transcode:MaxSizeGb</c>, D81 H-7). <c>DecideFlow</c>
/// fragt vor dem Start, <c>false</c> → 429 <see cref="PlaybackErrors.TranscodeSpace"/>. Umsetzung <c>m3-transcode</c>, Welle 0
/// immer <c>true</c> (Welle 0b, B-6).
/// </summary>
public interface ITranscodeSpace
{
    ValueTask<bool> HasSpaceAsync(CancellationToken cancellationToken);
}

/// <summary>
/// Codes der Admin-Hinweise der Wiedergabe (<c>IAdminNotices</c>, Texte <c>errors.playback.*</c> in <c>player.json</c>,
/// Welle 0b B-7). Scope: konfigurierte Hardware (<see cref="HardwareUnavailable"/>), Encoder (<see cref="EncoderFallback"/>) bzw.
/// Hardware-Beschleunigung von FFmpeg (<see cref="DecoderFallback"/>, <c>cuda</c>).
/// </summary>
public static class PlaybackNotices
{
    /// <summary><c>Transcode:Hardware</c> gesetzt, aber nicht nutzbar: Software statt Hardware.</summary>
    public const string HardwareUnavailable = "playback.hardware_unavailable";

    /// <summary>Der Hardware-Encoder scheiterte beim Start einer Session, diese Session läuft mit Software.</summary>
    public const string EncoderFallback = "playback.encoder_fallback";

    /// <summary>Hardware-Dekodieren (NVDEC) scheiterte beim Start einer Session, diese Session dekodiert in Software.</summary>
    public const string DecoderFallback = "playback.decoder_fallback";

    /// <summary><c>POST /system/transcoding/selftest</c> fand keinen funktionierenden Encoder der gewählten Hardware.</summary>
    public const string SelfTestFailed = "playback.selftest_failed";

    public static IReadOnlyList<string> All { get; } = [EncoderFallback, DecoderFallback, HardwareUnavailable, SelfTestFailed];
}

/// <summary>Fähigkeiten des Servers zum Transkodieren. Welle 0 nur Software, <c>m3-transcode</c> füllt Encoder und Selbsttest.</summary>
public interface ITranscodeCapabilities
{
    TranscodeCapabilities Current { get; }
}

/// <summary>
/// URL des Streams einer Session je Modus (D81): Direct Play <c>/files</c> (<c>m3-direct</c>), Remux und Transcode
/// HLS unter <c>/stream</c> (<c>m3-transcode</c>). <c>DecideFlow</c> nimmt die Fabrik, deren <see cref="Modes"/> den Modus enthält.
/// </summary>
public interface IStreamUrlFactory
{
    IReadOnlySet<PlaybackMode> Modes { get; }

    string CreateUrl(StreamUrlRequest request);
}

/// <summary>Eingabe einer <see cref="IStreamUrlFactory"/>. <see cref="Version"/> mit Dateien und Spuren.</summary>
public sealed record StreamUrlRequest(Guid SessionId, string Token, PlaybackDecision Decision, MediaVersion Version);

/// <summary>
/// Schreibt eine ausdrückliche Spurwahl als Präferenz der Serie nach <c>UserShowPrefs</c> (PLAYBACK „Spurwahl“, D81 B-8).
/// <c>null</c>-Felder bleiben unverändert. Welle 0 schreibt, die Regel „wann“ verfeinert <c>m3-direct</c>.
/// </summary>
public interface IShowPrefsWriter
{
    Task WriteAsync(Guid userId, Guid showId, ShowPrefsChange change, CancellationToken cancellationToken);

    /// <summary>
    /// Ersetzt die Präferenzen der Serie ganz (<c>PUT /items/{id}/playback-prefs</c>, D83). Alle Felder <c>null</c> löscht die
    /// Zeile, dann gelten wieder die Präferenzen des Users. Sprachen sind schon normalisiert.
    /// </summary>
    Task ReplaceAsync(Guid userId, Guid showId, ShowPrefsView prefs, CancellationToken cancellationToken);
}

/// <summary>Offene Sessions im Speicher (eine Instanz, D26): Limits, Medien-Requests und <c>GET /activity</c>.</summary>
public interface IActiveSessions
{
    /// <summary>Offene Sessions (aktiv und ruhend), nach <see cref="ActiveSession.StartedAt"/>.</summary>
    IReadOnlyList<ActiveSession> Snapshot();

    /// <summary>Eine offene Session oder <c>null</c>.</summary>
    ActiveSession? Find(Guid sessionId);
}

/// <summary>
/// Das Session-Register (D30, D32, D35, D81): einzige Stelle für 409 <c>playback.session_not_replaceable</c>, 429
/// <c>playback.limit_reached</c> und alle Limits (samt <c>MaxTranscodes</c> und <c>Playback:ServerMaxTranscodes</c>).
/// Hält offene Sessions und beendete IDs mit Grund bis <c>Playback:StreamIdleHours</c> im Speicher, veröffentlicht
/// <c>PlaybackSessionChanged</c> nach dem Commit. Welle 0 ist ein Durchstich ohne Limits, die Umsetzung ist <c>m3-sessions</c>.
/// </summary>
public interface ISessionRegistry : ISessionLiveness, IActiveSessions
{
    /// <summary>Startplatz 11 (D32): offene Sessions aus der DB laden.</summary>
    Task LoadAsync(CancellationToken cancellationToken);

    /// <summary>
    /// Neue Session oder Ersetzen der Session <see cref="PlaybackStart.SessionId"/> (gleiche Id, neue Entscheidung). Eine
    /// offene Session desselben Devices endet mit <c>Replaced</c>: UPDATE vor INSERT in einer Transaktion, Indexverletzung
    /// einmal wiederholt, sonst 409 <c>playback.session_conflict</c> (H-4).
    /// </summary>
    Task<PlaybackResult<SessionStarted>> StartOrReplaceAsync(PlaybackStart start, CancellationToken cancellationToken);

    /// <summary>
    /// Nach dem Commit eines Vorgangs, der Sessions in der DB beendet, gelöscht oder umgehängt hat (B-4). Nur Speicher,
    /// deshalb synchron. Aufrufer: <c>ItemPurger</c>, Zusammenführen, User löschen, <c>AuthRevocation</c>, Restore, <c>housekeeping</c>.
    /// </summary>
    void ApplyEnded(IReadOnlyCollection<SessionEnding> endings);

    /// <summary>Ein Medien-Request nach geprüftem Token zählt als Aktivität (Pausen-Regel D30 im Register).</summary>
    void Touch(Guid sessionId);

    /// <summary>
    /// Nach dem Commit von <c>PATCH /users/{id}</c>: neue Grenzen des Users für offene und künftige Sessions (Welle 0b, B-1).
    /// Leer/0 = unbegrenzt.
    /// </summary>
    void ApplyUserLimits(Guid userId, int? maxStreams, int? maxTranscodes);

    /// <summary>
    /// Markiert eine offene Session als blockiert (<see cref="SessionView.BlockedByTranscodeSpace"/>) oder hebt das auf
    /// (<c>null</c>). Aufrufer: <c>m3-transcode</c>, wenn es einen Prozess wegen Platz ablehnt bzw. wieder startet (B-6).
    /// </summary>
    void MarkBlocked(Guid sessionId, string? blockedBy);

    /// <summary><c>POST /sessions/{id}/progress</c> eines Users: Position, Pause, Aktivität (über den Schreibpuffer).</summary>
    Task<PlaybackResult<SessionView>> ReportProgressAsync(Guid sessionId, Guid userId, long positionTicks, bool paused, CancellationToken cancellationToken);

    /// <summary><c>DELETE /sessions/{id}</c>: eigener User oder Admin, Ende <c>Stopped</c> (bedingt, der erste Grund gewinnt).</summary>
    Task<PlaybackResult<SessionView>> StopAsync(Guid sessionId, Guid userId, bool isAdmin, CancellationToken cancellationToken);

    /// <summary><c>GET /sessions/{id}</c>: eigene Session (Admins jede), auch beendet bis <c>Playback:StreamIdleHours</c>; sonst <c>null</c>.</summary>
    ValueTask<SessionView?> GetAsync(Guid sessionId, Guid userId, bool isAdmin, CancellationToken cancellationToken);

    /// <summary>
    /// Timer <c>session-timeout</c>: schließt Sessions ohne Aktivität seit <c>Playback:StreamIdleHours</c> und meldet Übergänge
    /// aktiv ↔ ruhend als <c>SessionClientEvent</c> (SSE). Ergebnis: Zahl der geschlossenen Sessions.
    /// </summary>
    Task<int> CloseIdleAsync(CancellationToken cancellationToken);
}

/// <summary>
/// Folge eines Fortschritts nach dem Register (D81, H-1): <c>UserItemState</c>, Gesehen-Schwelle, <c>PlayEvent</c>,
/// Event <c>progress</c> (<c>m3-progress</c>). Aufgerufen von <c>POST /sessions/{id}/progress</c> und mit
/// <see cref="PlaybackProgress.Stopped"/> von <c>DELETE /sessions/{id}</c>. Welle 0 registriert keinen.
/// Schreibweg (M3 Welle 0d, B-3): die Position direkt je Meldung in einer kurzen Transaktion, kein eigener Puffer (ein
/// Puffer ist Nachzug, falls die Nachmessung ihn verlangt). Gesehen-Event und <c>Watched</c> nie gepuffert. Danach
/// <c>ProgressClientEvent</c> mit <c>Watched</c>, beim Gesehen-Übergang zusätzlich <c>item-state</c> für Item, Staffel und Serie.
/// </summary>
public interface IPlaybackProgressSink
{
    Task OnProgressAsync(PlaybackProgress progress, CancellationToken cancellationToken);
}

/// <summary>
/// Schreibpuffer für <c>PlaybackSession.LastStreamedAt</c>, <c>PausedSince</c> und <c>PositionTicks</c> (D81, H-1): Timer
/// <c>progress-flush</c> alle 30 s und Shutdown-Schritt 20. Je Session gewinnt der letzte Wert. <c>PlayEvent</c> und
/// <c>Watched</c> gehen nie hierüber, sondern direkt in die DB.
/// </summary>
public interface IPlaybackWriteBuffer
{
    void Write(PlaybackActivity activity);

    Task FlushAsync(CancellationToken cancellationToken);
}

/// <summary>
/// Ein Eintrag des Schreibpuffers. <see cref="PositionTicks"/> leer = unverändert. <see cref="PausedChanged"/>: dann wird
/// <see cref="PausedSince"/> geschrieben (auch <c>null</c>).
/// </summary>
public sealed record PlaybackActivity(Guid SessionId, DateTimeOffset LastStreamedAt, long? PositionTicks = null, bool PausedChanged = false, DateTimeOffset? PausedSince = null);

/// <summary>Art von <c>PlaybackSessionChanged</c> (D81, H-2).</summary>
public enum PlaybackSessionChangeKind
{
    Started,
    Replaced,
    DecisionChanged,
    Ended,
}
