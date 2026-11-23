using Snugshelf.Core.Entities;

namespace Snugshelf.Core.Playback;

/// <summary>
/// <c>POST /playback/decide</c> (PLAYBACK, D81). Ohne <see cref="MediaVersionId"/> wählt der Server die Version, mit
/// <see cref="SessionId"/> ersetzt er Entscheidung und URLs dieser Session (Spur- oder Qualitätswechsel, frische URLs).
/// <see cref="AudioStreamId"/>/<see cref="SubtitleStreamId"/> sind eine ausdrückliche Wahl, bei Episoden wird sie für die
/// Serie gemerkt. <see cref="MaxBitrate"/> in bit/s, zusätzlich zum Profil. Welle 0b: <see cref="SubtitleOff"/> schaltet
/// Untertitel ausdrücklich aus (H-6, nicht zusammen mit <see cref="SubtitleStreamId"/>), <see cref="UiLanguage"/> (BCP 47)
/// ist die Sprache der Oberfläche für Forced-Subs (B-5, sonst <c>User.Locale</c>).
/// </summary>
public sealed record DecideRequest(
    Guid ItemId,
    DeviceProfile DeviceProfile,
    Guid? MediaVersionId = null,
    Guid? SessionId = null,
    long? PositionTicks = null,
    Guid? AudioStreamId = null,
    Guid? SubtitleStreamId = null,
    long? MaxBitrate = null,
    bool SubtitleOff = false,
    string? UiLanguage = null);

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

/// <summary>
/// Eine aktive Session auf der Admin-Seite „Aktivität“ (<c>GET /activity</c>). Keine Client-IP (D80). Namen lädt der
/// Endpunkt in einer Abfrage je Liste (Welle 0b, B-8), <see cref="Encoder"/> ist der FFmpeg-Encoder einer Transcode-Session
/// (leer bei Direct Play und Remux, aus <c>ITranscodeManager.EncoderOf</c>).
/// </summary>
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
    DateTimeOffset LastStreamedAt,
    string UserName = "",
    string DeviceName = "",
    string ItemTitle = "",
    string? Encoder = null)
{
    public static ActivityView From(ActiveSession session, string userName, string deviceName, string itemTitle, string? encoder)
    {
        ArgumentNullException.ThrowIfNull(session);
        return new(session.SessionId, session.UserId, session.DeviceId, session.ItemId, session.Decision.Mode, session.Decision.Reasons,
            session.State, session.IsRemote, session.PositionTicks, session.PausedSince is not null, session.StartedAt, session.LastStreamedAt,
            userName, deviceName, itemTitle, encoder);
    }
}

/// <summary>Eine Sprache für Auswahllisten (<c>GET /playback/languages</c>, Welle 0b H-7): Code wie gespeichert und BCP 47 für die Anzeige.</summary>
public sealed record PlaybackLanguageView(string Code, string Bcp47);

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
    long? MaxSizeBytes,
    TranscodingSelfTest? SelfTest = null);

/// <summary>Letzter Selbsttest (Welle 0b, B-8): Zeitpunkt, Vorschlag für <c>Transcode:Hardware</c>, Ergebnis je Encoder.</summary>
public sealed record TranscodingSelfTest(DateTimeOffset TestedAt, string? SuggestedHardware, IReadOnlyList<EncoderTest> Encoders);

/// <summary>Ein Encoder im Selbsttest. <see cref="Error"/>: erste Zeile der FFmpeg-Meldung, ohne Pfade.</summary>
public sealed record EncoderTest(string Encoder, bool Ok, string? Error = null);

/// <summary>
/// Spurwahl je Serie (<c>GET/PUT /items/{id}/playback-prefs</c>, D83): Audiosprache, Untertitelmodus und Untertitelsprache
/// (ISO 639-2/B) des angemeldeten Users für eine Serie. <c>null</c> = es gilt die Präferenz des Users (<c>PlaybackPrefs</c>).
/// Gemerkt wird auch ohne diesen Aufruf: eine ausdrückliche Spurwahl bei einer Episode schreibt dieselben Felder.
/// </summary>
public sealed record ShowPrefsView(string? AudioLang = null, SubtitleMode? SubtitleMode = null, string? SubtitleLang = null)
{
    /// <summary>Normalisiert die Sprachen und prüft alles. Fehlertext für 400 <c>request.invalid</c> oder <c>null</c>.</summary>
    public (ShowPrefsView? Value, string? Error) Normalize()
    {
        var audio = PlaybackLanguages.Normalize(AudioLang);
        if (!string.IsNullOrWhiteSpace(AudioLang) && audio is null)
            return (null, $"Unknown audio language '{AudioLang}'.");
        var subtitle = PlaybackLanguages.Normalize(SubtitleLang);
        if (!string.IsNullOrWhiteSpace(SubtitleLang) && subtitle is null)
            return (null, $"Unknown subtitle language '{SubtitleLang}'.");
        if (SubtitleMode is { } mode && !Enum.IsDefined(mode))
            return (null, "Unknown subtitleMode.");
        return (new ShowPrefsView(audio, SubtitleMode, subtitle), null);
    }
}
