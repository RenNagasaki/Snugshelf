using System.ComponentModel;
using Snugshelf.Core.Entities;
using Snugshelf.Core.Problems;

namespace Snugshelf.Core.Playback;

/// <summary>
/// <c>POST /playback/decide</c> (PLAYBACK, D81). Ohne <see cref="MediaVersionId"/> wählt der Server die Version, mit
/// <see cref="SessionId"/> ersetzt er Entscheidung und URLs dieser Session (Spur- oder Qualitätswechsel, frische URLs).
/// <see cref="AudioStreamId"/>/<see cref="SubtitleStreamId"/> sind eine ausdrückliche Wahl, bei Episoden wird sie für die
/// Serie gemerkt. <see cref="MaxBitrate"/> in bit/s, zusätzlich zum Profil. Welle 0b: <see cref="SubtitleOff"/> schaltet
/// Untertitel ausdrücklich aus (H-6, nicht zusammen mit <see cref="SubtitleStreamId"/>), <see cref="UiLanguage"/> (BCP 47)
/// ist die Sprache der Oberfläche für Forced-Subs (B-5, sonst <c>UiLanguages.Effective</c> mit <c>User.Locale</c>, D162).
/// </summary>
/// <param name="ChannelId">
/// Client stitching (M6): decide the item of a program of this channel. The channel must be visible to the caller, else 404
/// <c>channel.not_found</c>; the item must be the item of a program inside the decide window (starts at the latest
/// <c>LiveTv:PreloadLeadSeconds</c> + 30 s from now, ended at most <c>Playback:StreamIdleHours</c> ago), else 404
/// <c>item.not_found</c>. The item is then read without the library filter (filler clips), the version defaults to the
/// program's, the channel's audio and subtitle rules choose the tracks and series preferences are never written.
/// </param>
/// <param name="PreloadFor">
/// Client stitching (M6): open the session as the preload of the next program for the device's current session with this
/// id, which must be the caller's open normal session on the same device and channel; requires <see cref="ChannelId"/> and
/// no <see cref="SessionId"/>. Otherwise 409 <c>playback.preload_invalid</c>.
/// </param>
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
    string? UiLanguage = null,
    [property: Description("Client stitching: decide the item of a program of this channel. 404 channel.not_found when the channel is unknown "
        + "or not visible; 404 item.not_found when the item is not the item of a program inside the decide window (starts at the latest "
        + "LiveTv:PreloadLeadSeconds + 30 s from now, ended at most Playback:StreamIdleHours ago). The item is read without the library "
        + "filter, the version defaults to the program's, the channel's audio and subtitle rules choose the tracks, series preferences "
        + "are never written.")]
    Guid? ChannelId = null,
    [property: Description("Client stitching: open the session as the preload of the next program for the current session with this id "
        + "(the caller's open normal session on the same device and channel). Requires channelId and no sessionId. "
        + "409 playback.preload_invalid otherwise.")]
    Guid? PreloadFor = null,
    [property: Description("Decode-error fallback (D157): the client could not decode the remux or direct-play stream of the session "
        + "given by sessionId. The server continues that session as a forced transcode of the session's version from positionTicks, keeps "
        + "its tracks, and later decides with sessionId for that version stay transcode. Requires sessionId of the caller's open session "
        + "on this device and item; not with channelId or preloadFor: 400 playback.fallback_invalid. A foreign or ended session, or a "
        + "mediaVersionId other than the session's: 409 playback.session_not_replaceable. 429 playback.limit_reached, "
        + "playback.transcode_space like any switch to transcode.")]
    PlaybackFallback? Fallback = null);

/// <summary>
/// Why a client asks <c>decide</c> for a forced transcode of its running session (D157 (10)). <see cref="DecodeError"/>: the
/// player could not decode the remux or direct-play stream (open-GOP seek, PLAYBACK "Decode error after a seek").
/// </summary>
public enum PlaybackFallback
{
    DecodeError,
}

/// <summary>
/// Antwort von <c>decide</c>: Session, Modus samt Begründungen (<see cref="PlaybackReasons"/>), signierte Stream-URL und
/// Untertitel-URLs (relativ zur Basis, gültig solange die Session lebt, D17). Für den Spurwechsel im Player (M3 Welle 0d,
/// B-2): <see cref="AudioTracks"/> und <see cref="SubtitleTracks"/> = alle Spuren der abgespielten Datei (auch Bild-Untertitel,
/// die nur eingebrannt gehen), dazu die gewählten Spuren und <see cref="SubtitleBurned"/>. Die Auswahl im Player kommt aus
/// <c>decide</c>, nicht aus der Item-API.
/// </summary>
public sealed record DecideResponse(
    Guid SessionId,
    PlaybackMode Mode,
    IReadOnlyList<string> Reasons,
    string StreamUrl,
    IReadOnlyList<SubtitleTrack> Subtitles,
    long StartPositionTicks,
    IReadOnlyList<TrackOption> AudioTracks,
    IReadOnlyList<TrackOption> SubtitleTracks,
    Guid? AudioStreamId,
    Guid? SubtitleStreamId,
    bool SubtitleBurned);

/// <summary>
/// Eine wählbare Spur der abgespielten Datei. <see cref="Language"/> als BCP 47 (leer = unbekannt), <see cref="Codec"/> aus dem
/// Vokabular (leer = unbekannt), <see cref="Image"/> = Bild-Untertitel (nur per Einbrennen, erzwingt Transcode).
/// </summary>
public sealed record TrackOption(Guid StreamId, string? Language, string? Title, string? Codec, int? Channels, bool Forced, bool Default, bool Image);

/// <summary>
/// A text subtitle track. <see cref="Url"/> is the WebVTT file, <see cref="AssUrl"/> the same track as ASS (styles,
/// positions, typesetting), <see cref="InfoUrl"/> its <see cref="SubtitleInfo"/> (D134). <see cref="Language"/> as BCP 47
/// (for <c>srclang</c>), empty when unknown.
/// </summary>
public sealed record SubtitleTrack(Guid StreamId, string? Language, string Url, bool Forced, string AssUrl, string InfoUrl);

/// <summary>
/// <c>GET /subtitles/{id}/info</c> (D134): <see cref="Typeset"/> = the ASS output needs libass (ASS/SSA source or override
/// tags beyond bold, italic, underline and strike-out, and its letters are covered by the fonts it gets). <see cref="Fonts"/>
/// = the font attachments of the track's version, filled only when <see cref="Typeset"/>.
/// </summary>
public sealed record SubtitleInfo(bool Typeset, IReadOnlyList<SubtitleFont> Fonts);

/// <summary>
/// A font attachment of the version: <see cref="Url"/> relative like <see cref="SubtitleTrack.Url"/>, <see cref="Names"/> =
/// family, full and PostScript names from the sfnt <c>name</c> table (empty for WOFF/WOFF2), <see cref="Size"/> in bytes.
/// </summary>
public sealed record SubtitleFont(string Url, IReadOnlyList<string> Names, long Size);

/// <summary><c>POST /sessions/{id}/progress</c> alle 10 s, bei Pause, Seek und Stop (PLAYBACK „Fortschritt“).</summary>
public sealed record ProgressRequest(long PositionTicks, bool Paused);

/// <summary>
/// Eine aktive Session auf der Admin-Seite „Aktivität“ (<c>GET /activity</c>). Keine Client-IP (D80). Namen lädt der
/// Endpunkt in einer Abfrage je Liste (Welle 0b, B-8), <see cref="Encoder"/> ist der FFmpeg-Encoder einer Transcode-Session
/// (leer bei Direct Play und Remux, aus <c>ITranscodeManager.EncoderOf</c>). Bei Folgen zusätzlich Serie, Staffel- und
/// Folgennummer (M3 Welle 0d, Review M-3), sonst leer.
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
    string? Encoder = null,
    string? ShowTitle = null,
    int? SeasonNumber = null,
    int? EpisodeNumber = null)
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
        return PlaybackPrefs.LanguageError(AudioLang, SubtitleMode, SubtitleLang, out var audio, out var subtitle) is { } error
            ? (null, error)
            : (new ShowPrefsView(audio, SubtitleMode, subtitle), null);
    }

    /// <summary>Every field <see cref="Normalize"/> refuses, keyed by its body path, with its server text (D173).</summary>
    public IReadOnlyList<ProblemField> ProblemFields()
    {
        var fields = new List<ProblemField>();
        if (!string.IsNullOrWhiteSpace(AudioLang) && PlaybackLanguages.Normalize(AudioLang) is null)
            fields.Add(new("audioLang", ProblemText.Of("problems.request.invalid.playback_audio_language")));
        if (SubtitleMode is { } mode && !Enum.IsDefined(mode))
            fields.Add(new("subtitleMode", ProblemText.Of("problems.request.invalid.playback_subtitle_mode")));
        if (!string.IsNullOrWhiteSpace(SubtitleLang) && PlaybackLanguages.Normalize(SubtitleLang) is null)
            fields.Add(new("subtitleLang", ProblemText.Of("problems.request.invalid.playback_subtitle_language")));
        return fields;
    }
}
