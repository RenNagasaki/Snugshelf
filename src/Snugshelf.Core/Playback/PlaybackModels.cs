using System.Text.Json;
using System.Text.Json.Serialization;
using Snugshelf.Core.Entities;
using Snugshelf.Core.Problems;

namespace Snugshelf.Core.Playback;

/// <summary>
/// Geräteprofil, das der Client bei <c>decide</c> mitschickt (PLAYBACK „Geräteprofil“, D81). Nur Werte aus dem
/// Vokabular (<see cref="MediaContainers"/>, <see cref="VideoCodecs"/>, <see cref="AudioCodecs"/>,
/// <see cref="SubtitleFormats"/>, <see cref="MaxQualities"/>), Prüfung über <see cref="Validate"/>.
/// </summary>
public sealed record DeviceProfile(
    IReadOnlyList<string>? Containers = null,
    IReadOnlyList<VideoCodecProfile>? Video = null,
    IReadOnlyList<AudioCodecProfile>? Audio = null,
    SubtitleProfile? Subtitles = null,
    long? MaxBitrate = null,
    string? MaxResolution = null)
{
    /// <summary>Obergrenze je Liste, ein Profil ist klein.</summary>
    public const int MaxEntries = 32;

    /// <summary>Fehlertext für 400 <c>playback.profile_invalid</c>, sonst <c>null</c>.</summary>
    public string? Validate() => Problem()?.Message;

    /// <summary>The 400 <c>playback.profile_invalid</c> of the first refused value with its server text (D173), else <c>null</c>.</summary>
    public PlaybackFailure? Problem()
    {
        if (Count(Containers) > MaxEntries || Count(Video) > MaxEntries || Count(Audio) > MaxEntries || Count(Subtitles?.Text) > MaxEntries)
            return Invalid($"At most {MaxEntries} entries per list.", ProblemText.Of("problems.playback.profile_invalid.list_too_long", ("max", MaxEntries)));
        if (Containers?.FirstOrDefault(c => !MediaContainers.All.Contains(c)) is { } container)
            return Invalid($"Unknown container '{container}'.", ProblemText.Of("problems.playback.profile_invalid.container", ("container", container)));
        // A list pattern, not "is { }": an entry sent as null must be refused here, not slip through to the next check.
        if (Video?.Where(v => v is null || !VideoCodecs.All.Contains(v.Codec)).Take(1).ToList() is [var video])
            return Invalid($"Unknown video codec '{video?.Codec}'.", Named("problems.playback.profile_invalid.video_codec", video?.Codec));
        if (Video?.FirstOrDefault(v => Count(v.Profiles) > MaxEntries
                || v.Profiles?.Any(p => p is null || !VideoProfiles.IsKnown(v.Codec, p)) == true
                || v.MaxBitDepth is < VideoProfiles.MinBitDepth or > VideoProfiles.MaxBitDepth) is { } invalid)
            return Invalid($"Invalid profiles or maxBitDepth for video codec '{invalid.Codec}'.", Named("problems.playback.profile_invalid.video_profile", invalid.Codec));
        if (Audio?.Where(a => a is null || !AudioCodecs.All.Contains(a.Codec) || a.MaxChannels is <= 0 or > 32).Take(1).ToList() is [var audio])
            return Invalid($"Unknown audio codec '{audio?.Codec}' or invalid maxChannels.", Named("problems.playback.profile_invalid.audio_codec", audio?.Codec));
        if (Subtitles?.Text?.FirstOrDefault(s => !SubtitleFormats.All.Contains(s) || SubtitleFormats.IsImage(s)) is { } subtitle)
            return Invalid($"Unknown text subtitle format '{subtitle}'.", ProblemText.Of("problems.playback.profile_invalid.subtitle_format", ("format", subtitle)));
        if (MaxBitrate is < 0)
            return Invalid("maxBitrate must not be negative.", ProblemText.Of("problems.playback.profile_invalid.max_bitrate"));
        if (MaxResolution is not null && !MaxQualities.IsValid(MaxResolution))
            return Invalid($"Unknown maxResolution '{MaxResolution}'.", ProblemText.Of("problems.playback.profile_invalid.max_resolution", ("resolution", MaxResolution)));
        return null;
    }

    private static PlaybackFailure Invalid(string message, ProblemText? text) => new(400, PlaybackErrors.ProfileInvalid, message, text);

    // A list entry sent as null has no codec to name; the default text of the code covers it.
    private static ProblemText? Named(string key, string? codec) => codec is null ? null : ProblemText.Of(key, ("codec", codec));

    private static int Count<T>(IReadOnlyList<T>? list) => list?.Count ?? 0;
}

/// <summary>
/// Ein Video-Codec des Geräts. <see cref="Hdr"/>: unterstützte HDR-Formate (<c>hdr10</c>, <c>hlg</c>, <c>dv</c>).
/// <see cref="Profiles"/>: dekodierbare Profile in der Schreibweise von ffprobe (<see cref="VideoProfiles.Known"/>),
/// <see cref="MaxBitDepth"/>: höchste Bittiefe (8 bis 16). Leer = Standard aus <see cref="VideoProfiles.Default"/> und
/// <see cref="VideoProfiles.DefaultMaxBitDepth"/> (D87).
/// </summary>
public sealed record VideoCodecProfile(
    string Codec,
    string? MaxLevel = null,
    IReadOnlyList<string>? Hdr = null,
    IReadOnlyList<string>? Profiles = null,
    int? MaxBitDepth = null);

/// <summary>Ein Audio-Codec des Geräts, <see cref="MaxChannels"/> leer = beliebig.</summary>
public sealed record AudioCodecProfile(string Codec, int? MaxChannels = null);

/// <summary>Text-Formate, die das Gerät selbst darstellt (meist <c>webvtt</c>), und ob es Bild-Untertitel kann.</summary>
public sealed record SubtitleProfile(IReadOnlyList<string>? Text = null, bool Image = false);

/// <summary>
/// Ergebnis von <see cref="IPlaybackDecider"/> und Schema der Spalte <c>PlaybackSession.Decision</c> (D81, als JSON über
/// <see cref="PlaybackJson"/>). Spur-IDs sind <c>MediaStream.Id</c> ohne FK. <see cref="Burn"/>: Untertitel einbrennen.
/// <see cref="Container"/>, <see cref="VideoCodec"/>, <see cref="AudioCodec"/>, <see cref="MaxBitrate"/> und
/// <see cref="Resolution"/> beschreiben das Ziel (bei Direct Play die Quelle). Welle 0b (Review 2026-11-23 B-3):
/// <see cref="VideoCopy"/>/<see cref="AudioCopy"/> = Spur unverändert übernehmen (bei <c>Remux</c> immer
/// <see cref="VideoCopy"/>), <see cref="AudioChannels"/> = Kanäle des Ziel-Audios beim Umkodieren (leer = wie die Quelle),
/// <see cref="VideoRange"/> = Ziel-Dynamikumfang (<see cref="VideoRanges"/>, <c>sdr</c> bei HDR-Quelle heißt Tonemapping).
/// <c>m3-transcode</c> liest nur diese Felder, nie <see cref="Reasons"/> (Anzeige-Codes). Ältere Zeilen ohne die Felder
/// lesen sich mit den Standardwerten.
/// <see cref="Fallback"/> marks a forced transcode (D157 (10)); it stays <c>null</c> otherwise, so unforced decisions serialize
/// exactly as before and keep their stream revision (<see cref="PlaybackJson"/> omits nulls).
/// </summary>
public sealed record PlaybackDecision(
    PlaybackMode Mode,
    IReadOnlyList<string> Reasons,
    Guid? VideoStreamId,
    Guid? AudioStreamId,
    Guid? SubtitleStreamId,
    bool Burn,
    string? Container = null,
    string? VideoCodec = null,
    string? AudioCodec = null,
    long? MaxBitrate = null,
    string? Resolution = null,
    bool VideoCopy = true,
    bool AudioCopy = true,
    int? AudioChannels = null,
    string? VideoRange = null,
    PlaybackFallback? Fallback = null);

/// <summary>Dynamikumfang eines Videos (Quelle in <c>MediaStream.VideoRange</c>, Ziel in <see cref="PlaybackDecision.VideoRange"/>).</summary>
public static class VideoRanges
{
    public const string Sdr = "sdr";
    public const string Hdr10 = "hdr10";
    public const string Hlg = "hlg";
    public const string DolbyVision = "dv";

    public static IReadOnlySet<string> All { get; } = new HashSet<string>(StringComparer.Ordinal) { Sdr, Hdr10, Hlg, DolbyVision };
}

/// <summary>
/// Präferenzen eines Users (<c>User.PlaybackPrefs</c>, D81): Audiosprache und Untertitelsprache in ISO 639-2/B,
/// Untertitelmodus, höchste Qualität (<see cref="MaxQualities"/>). Leer = Standard (Original-Audio, Untertitel aus, original).
/// </summary>
public sealed record PlaybackPrefs(string? AudioLang = null, SubtitleMode? SubtitleMode = null, string? SubtitleLang = null, string? MaxQuality = null)
{
    public static PlaybackPrefs Empty { get; } = new();

    /// <summary>Normalisiert die Sprachen und prüft alles. Fehlertext für 400 <c>request.invalid</c> oder <c>null</c>.</summary>
    public (PlaybackPrefs? Value, string? Error) Normalize()
    {
        if (LanguageError(AudioLang, SubtitleMode, SubtitleLang, out var audio, out var subtitle) is { } error)
            return (null, error);
        if (MaxQuality is not null && !MaxQualities.IsValid(MaxQuality))
            return (null, $"Unknown maxQuality '{MaxQuality}'.");
        return (new PlaybackPrefs(audio, SubtitleMode, subtitle, MaxQuality), null);
    }

    /// <summary>Gemeinsame Prüfung für User- und Serien-Präferenzen (<see cref="ShowPrefsView"/>): Sprachen normalisiert, Modus bekannt.</summary>
    internal static string? LanguageError(string? audioLang, SubtitleMode? subtitleMode, string? subtitleLang, out string? audio, out string? subtitle)
    {
        audio = PlaybackLanguages.Normalize(audioLang);
        subtitle = PlaybackLanguages.Normalize(subtitleLang);
        if (!string.IsNullOrWhiteSpace(audioLang) && audio is null)
            return $"Unknown audio language '{audioLang}'.";
        if (!string.IsNullOrWhiteSpace(subtitleLang) && subtitle is null)
            return $"Unknown subtitle language '{subtitleLang}'.";
        return subtitleMode is { } mode && !Enum.IsDefined(mode) ? "Unknown subtitleMode." : null;
    }
}

/// <summary>Gemerkte Spurwahl je Serie (<c>UserShowPrefs</c>), nur die gesetzten Felder.</summary>
public sealed record ShowPlaybackPrefs(Guid ShowId, string? AudioLang, SubtitleMode? SubtitleMode, string? SubtitleLang = null);

/// <summary>
/// Was der Server transkodieren kann (<see cref="ITranscodeCapabilities"/>, Selbsttest von <c>m3-transcode</c>).
/// <see cref="VideoEncoders"/> sind FFmpeg-Namen (<c>libx264</c>, <c>h264_nvenc</c>) für Status und Selbsttest,
/// <see cref="TargetVideoCodecs"/> die Ziel-Codecs aus dem Vokabular (<see cref="VideoCodecs"/>), die der Decider wählen darf
/// (Welle 0b, B-3). <see cref="HardwareDecode"/>: Hardware-Dekodieren vor dem Hardware-Encoder (NVDEC bei NVENC, wenn FFmpeg
/// <c>-hwaccel cuda</c> kennt), scheitert es, dekodiert die Session in Software (<see cref="PlaybackNotices.DecoderFallback"/>).
/// </summary>
public sealed record TranscodeCapabilities(
    string Hardware, IReadOnlyList<string> VideoEncoders, bool HardwareAvailable, IReadOnlyList<string> TargetVideoCodecs, bool HardwareDecode = false)
{
    /// <summary>Welle 0: nur Software, Ziel H.264.</summary>
    public static TranscodeCapabilities Software { get; } = new("none", ["libx264"], false, [VideoCodecs.H264]);
}

/// <summary>
/// Alles, was <c>DecideFlow</c> vor dem Decider lädt (D81, B-8): User und Device frisch aus der DB, <see cref="IsRemote"/>
/// über <c>Http:TrustedProxies</c>/<c>Http:LocalNetworks</c>, <see cref="RequestedMaxBitrate"/> = min(Profil, Anfrage),
/// Präferenzen des Users und der Serie, Fähigkeiten des Servers. <c>MaxRemoteBitrate</c> wendet der Decider an.
/// <see cref="UiLanguage"/> (ISO 639-2/B) für Forced-Subs: <c>uiLanguage</c> aus <c>decide</c>, sonst <c>UiLanguages.Effective</c> mit <c>User.Locale</c>
/// (Welle 0b, B-5).
/// </summary>
public sealed record PlaybackContext(
    User User,
    Device Device,
    bool IsRemote,
    long? RequestedMaxBitrate,
    PlaybackPrefs Prefs,
    ShowPlaybackPrefs? ShowPrefs,
    TranscodeCapabilities Server,
    string? UiLanguage = null)
{
    /// <summary>Wirksame Grenze: <see cref="RequestedMaxBitrate"/>, remote zusätzlich <c>User.MaxRemoteBitrate</c> (0/leer = unbegrenzt, D39).</summary>
    public long? EffectiveMaxBitrate
    {
        get
        {
            return PlaybackLimits.Min(RequestedMaxBitrate, IsRemote ? User.MaxRemoteBitrate : null);
        }
    }
}

/// <summary>Grenzen der Wiedergabe (D39): leer oder 0 = unbegrenzt.</summary>
public static class PlaybackLimits
{
    /// <summary>Die engere von zwei Grenzen, <c>null</c> = unbegrenzt.</summary>
    public static long? Min(long? a, long? b) => (a is > 0 ? a : null, b is > 0 ? b : null) switch
    {
        ({ } x, { } y) => Math.Min(x, y),
        ({ } x, null) => x,
        (null, { } y) => y,
        _ => null,
    };
}

/// <summary>
/// Eingabe des Deciders. <see cref="Version"/> mit <c>Files</c> und deren <c>Streams</c> geladen. <see cref="SubtitleOff"/>:
/// der Client hat Untertitel ausdrücklich ausgeschaltet (Welle 0b, H-6), dann ist <see cref="SubtitleStreamId"/> leer.
/// <see cref="AudioCarried"/>/<see cref="SubtitleCarried"/>: the value was not named by the request but kept from the running
/// session (<c>decide</c> with <c>sessionId</c>, D133); it decides like a named track but is never a series preference.
/// <see cref="Fallback"/>: forced transcode (D157 (10)), from the request or kept from the session's decision on the same version.
/// </summary>
public sealed record PlaybackDecisionInput(
    PlaybackContext Context,
    MediaVersion Version,
    DeviceProfile Profile,
    Guid? AudioStreamId,
    Guid? SubtitleStreamId,
    bool SubtitleOff = false,
    bool AudioCarried = false,
    bool SubtitleCarried = false,
    PlaybackFallback? Fallback = null)
{
    /// <summary>Only what the request named, the input for <see cref="IPlaybackDecider.ShowPrefsFor"/>.</summary>
    public PlaybackDecisionInput Requested() => this with
    {
        AudioStreamId = AudioCarried ? null : AudioStreamId,
        SubtitleStreamId = SubtitleCarried ? null : SubtitleStreamId,
        SubtitleOff = !SubtitleCarried && SubtitleOff,
        AudioCarried = false,
        SubtitleCarried = false,
    };
}

/// <summary>
/// Was <c>DecideFlow</c> nach einer ausdrücklichen Spurwahl einer Episode an die Serie schreibt (<c>UserShowPrefs</c>), aus
/// <see cref="IPlaybackDecider.ShowPrefsFor"/>. <c>null</c>-Felder bleiben unverändert (Welle 0b, H-6).
/// </summary>
public sealed record ShowPrefsChange(string? AudioLang, SubtitleMode? SubtitleMode, string? SubtitleLang = null);

/// <summary>Zustand einer Session aus Sicht der API (D30, D35).</summary>
public enum SessionState
{
    Active,
    Dormant,
    Ended,
}

/// <summary>
/// <c>GET /sessions/{id}</c> (D35): nach jedem Abspielfehler fragt der Client hier. <see cref="BlockedBy"/> = <c>limit</c>,
/// wenn die Session ruhend über einem Limit liegt, <c>transcode_space</c>, wenn <c>m3-transcode</c> den Prozess der Session
/// wegen <c>Transcode:MaxSizeGb</c> abgelehnt hat (über <see cref="ISessionRegistry.MarkBlocked"/>, Welle 0b B-6). Eine beendete Session bleibt bis <c>Playback:StreamIdleHours</c>
/// mit <see cref="EndReason"/> abfragbar, auch wenn ihre Zeile schon gelöscht ist (D81, M-6).
/// </summary>
public sealed record SessionView(Guid Id, Guid ItemId, PlaybackMode Mode, SessionState State, SessionEndReason? EndReason = null, string? BlockedBy = null)
{
    public const string BlockedByLimit = "limit";

    public const string BlockedByTranscodeSpace = "transcode_space";
}

/// <summary>Eine offene Session im Register, für Limits, Medien-Requests und die Seite „Aktivität“ (<see cref="IActiveSessions"/>).</summary>
public sealed record ActiveSession(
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
    SessionState State);

/// <summary>
/// Start oder Ersetzen über <see cref="ISessionRegistry.StartOrReplaceAsync"/> (D81, B-8). <see cref="MaxStreams"/> und
/// <see cref="MaxTranscodes"/> lädt <c>DecideFlow</c> frisch mit dem User (leer/0 = unbegrenzt, D39). Das Register hält
/// sie je User im Speicher, Änderungen kommen über <see cref="ISessionRegistry.ApplyUserLimits"/>, nie aus der DB im
/// Medien-Request (Welle 0b, B-1).
/// </summary>
public sealed record PlaybackStart(
    Guid UserId,
    Guid DeviceId,
    Guid ItemId,
    Guid MediaVersionId,
    PlaybackDecision Decision,
    bool IsRemote,
    long? PositionTicks,
    Guid? SessionId,
    int? MaxStreams = null,
    int? MaxTranscodes = null);

/// <summary>Ergebnis eines Starts: neue oder fortgesetzte Session (<see cref="Kind"/>) und die Startposition.</summary>
public sealed record SessionStarted(Guid SessionId, long StartPositionTicks, PlaybackSessionChangeKind Kind);

/// <summary>Was mit einer Session in der DB passiert ist (<see cref="ISessionEndings"/>, D81 B-4).</summary>
public enum SessionEndingKind
{
    /// <summary>Beendet, die Zeile bleibt.</summary>
    Ended,

    /// <summary>Gelöscht (Purge, User gelöscht, Aufbewahrung). <see cref="SessionEnding.Reason"/> = Grund des Endes, falls offen.</summary>
    Deleted,

    /// <summary>Beim Zusammenführen an ein anderes Item gehängt (<see cref="SessionEnding.ItemId"/>), läuft weiter.</summary>
    Moved,
}

/// <summary>Eine Meldung aus der DB ans Register, nach dem Commit über <see cref="ISessionRegistry.ApplyEnded"/>.</summary>
public sealed record SessionEnding(Guid SessionId, SessionEndingKind Kind, SessionEndReason? Reason = null, Guid? ItemId = null);

/// <summary>
/// Fehler eines Wiedergabe-Vorgangs: Status, <c>code</c> (<see cref="PlaybackErrors"/>) und englischer Titel, dazu der
/// Server-Text der Stelle (D173; ohne ihn gilt der Standardtext des Codes).
/// </summary>
public sealed record PlaybackFailure(int Status, string Code, string Message, ProblemText? Text = null, IReadOnlyList<ProblemField>? Fields = null)
    : IProblemOutcome;

/// <summary>Wert oder Fehler.</summary>
public sealed record PlaybackResult<T>(T? Value, PlaybackFailure? Failure = null)
{
    public static PlaybackResult<T> Ok(T value) => new(value);

    public static PlaybackResult<T> Fail(int status, string code, string message) => new(default, new PlaybackFailure(status, code, message));

    public static PlaybackResult<T> Fail(int status, string code, string message, ProblemText text, IReadOnlyList<ProblemField>? fields = null) =>
        new(default, new PlaybackFailure(status, code, message, text, fields));

    public static PlaybackResult<T> Fail(PlaybackFailure failure) => new(default, failure);
}

/// <summary>
/// Ein Fortschritt, an die <see cref="IPlaybackProgressSink"/>s nach dem Register (D81, H-1). <see cref="MediaVersionId"/> ist
/// die Version der Session (Laufzeit für die Gesehen-Schwelle, M3 Welle 0d), leer nur, wenn das Register die Session nicht
/// mehr kennt.
/// </summary>
public sealed record PlaybackProgress(Guid SessionId, Guid UserId, Guid ItemId, Guid? MediaVersionId, long PositionTicks, bool Paused, bool Stopped);

/// <summary>JSON der Spalten <c>PlaybackSession.Decision</c> und <c>User.PlaybackPrefs</c>: camelCase, Enums als Text.</summary>
public static class PlaybackJson
{
    public static JsonSerializerOptions Options { get; } = new(JsonSerializerDefaults.Web)
    {
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        Converters = { new JsonStringEnumConverter(JsonNamingPolicy.CamelCase) },
    };

    public static string Serialize(PlaybackDecision decision)
    {
        var json = JsonSerializer.Serialize(decision, Options);
        return json.Length <= PlaybackSession.MaxDecisionLength
            ? json
            : throw new InvalidOperationException("The playback decision is too long for PlaybackSession.Decision.");
    }

    /// <summary><c>null</c> bei leerem oder kaputtem Text (ältere Zeile).</summary>
    public static PlaybackDecision? ReadDecision(string? json) => Read<PlaybackDecision>(json);

    public static string? Serialize(PlaybackPrefs prefs) =>
        prefs == PlaybackPrefs.Empty ? null : JsonSerializer.Serialize(prefs, Options);

    public static PlaybackPrefs ReadPrefs(string? json) => Read<PlaybackPrefs>(json) ?? PlaybackPrefs.Empty;

    private static T? Read<T>(string? json) where T : class
    {
        if (string.IsNullOrWhiteSpace(json))
            return null;
        try
        {
            return JsonSerializer.Deserialize<T>(json, Options);
        }
        catch (JsonException)
        {
            return null;
        }
    }
}
