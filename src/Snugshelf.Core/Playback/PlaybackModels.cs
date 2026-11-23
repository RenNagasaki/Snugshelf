using System.Text.Json;
using System.Text.Json.Serialization;
using Snugshelf.Core.Entities;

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
    public string? Validate()
    {
        if (Count(Containers) > MaxEntries || Count(Video) > MaxEntries || Count(Audio) > MaxEntries || Count(Subtitles?.Text) > MaxEntries)
            return $"At most {MaxEntries} entries per list.";
        if (Containers?.FirstOrDefault(c => !MediaContainers.All.Contains(c)) is { } container)
            return $"Unknown container '{container}'.";
        if (Video?.FirstOrDefault(v => v is null || !VideoCodecs.All.Contains(v.Codec)) is { } video)
            return $"Unknown video codec '{video?.Codec}'.";
        if (Audio?.FirstOrDefault(a => a is null || !AudioCodecs.All.Contains(a.Codec) || a.MaxChannels is <= 0 or > 32) is { } audio)
            return $"Unknown audio codec '{audio?.Codec}' or invalid maxChannels.";
        if (Subtitles?.Text?.FirstOrDefault(s => !SubtitleFormats.All.Contains(s) || SubtitleFormats.IsImage(s)) is { } subtitle)
            return $"Unknown text subtitle format '{subtitle}'.";
        if (MaxBitrate is < 0)
            return "maxBitrate must not be negative.";
        if (MaxResolution is not null && !MaxQualities.IsValid(MaxResolution))
            return $"Unknown maxResolution '{MaxResolution}'.";
        return null;
    }

    private static int Count<T>(IReadOnlyList<T>? list) => list?.Count ?? 0;
}

/// <summary>Ein Video-Codec des Geräts. <see cref="Hdr"/>: unterstützte HDR-Formate (<c>hdr10</c>, <c>hlg</c>, <c>dv</c>).</summary>
public sealed record VideoCodecProfile(string Codec, string? MaxLevel = null, IReadOnlyList<string>? Hdr = null);

/// <summary>Ein Audio-Codec des Geräts, <see cref="MaxChannels"/> leer = beliebig.</summary>
public sealed record AudioCodecProfile(string Codec, int? MaxChannels = null);

/// <summary>Text-Formate, die das Gerät selbst darstellt (meist <c>webvtt</c>), und ob es Bild-Untertitel kann.</summary>
public sealed record SubtitleProfile(IReadOnlyList<string>? Text = null, bool Image = false);

/// <summary>
/// Ergebnis von <see cref="IPlaybackDecider"/> und Schema der Spalte <c>PlaybackSession.Decision</c> (D81, als JSON über
/// <see cref="PlaybackJson"/>). Spur-IDs sind <c>MediaStream.Id</c> ohne FK. <see cref="Burn"/>: Untertitel einbrennen.
/// <see cref="Container"/>, <see cref="VideoCodec"/>, <see cref="AudioCodec"/>, <see cref="MaxBitrate"/> und
/// <see cref="Resolution"/> beschreiben das Ziel (bei Direct Play die Quelle).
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
    string? Resolution = null);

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
        var audio = PlaybackLanguages.Normalize(AudioLang);
        if (!string.IsNullOrWhiteSpace(AudioLang) && audio is null)
            return (null, $"Unknown audio language '{AudioLang}'.");
        var subtitle = PlaybackLanguages.Normalize(SubtitleLang);
        if (!string.IsNullOrWhiteSpace(SubtitleLang) && subtitle is null)
            return (null, $"Unknown subtitle language '{SubtitleLang}'.");
        if (MaxQuality is not null && !MaxQualities.IsValid(MaxQuality))
            return (null, $"Unknown maxQuality '{MaxQuality}'.");
        if (SubtitleMode is { } mode && !Enum.IsDefined(mode))
            return (null, "Unknown subtitleMode.");
        return (new PlaybackPrefs(audio, SubtitleMode, subtitle, MaxQuality), null);
    }
}

/// <summary>Gemerkte Spurwahl je Serie (<c>UserShowPrefs</c>), nur die gesetzten Felder.</summary>
public sealed record ShowPlaybackPrefs(Guid ShowId, string? AudioLang, SubtitleMode? SubtitleMode);

/// <summary>Was der Server transkodieren kann (<see cref="ITranscodeCapabilities"/>, Selbsttest von <c>m3-transcode</c>).</summary>
public sealed record TranscodeCapabilities(string Hardware, IReadOnlyList<string> VideoEncoders, bool HardwareAvailable)
{
    /// <summary>Welle 0: nur Software.</summary>
    public static TranscodeCapabilities Software { get; } = new("none", ["libx264"], false);
}

/// <summary>
/// Alles, was <c>DecideFlow</c> vor dem Decider lädt (D81, B-8): User und Device frisch aus der DB, <see cref="IsRemote"/>
/// über <c>Http:TrustedProxies</c>/<c>Http:LocalNetworks</c>, <see cref="RequestedMaxBitrate"/> = min(Profil, Anfrage),
/// Präferenzen des Users und der Serie, Fähigkeiten des Servers. <c>MaxRemoteBitrate</c> wendet der Decider an.
/// </summary>
public sealed record PlaybackContext(
    User User,
    Device Device,
    bool IsRemote,
    long? RequestedMaxBitrate,
    PlaybackPrefs Prefs,
    ShowPlaybackPrefs? ShowPrefs,
    TranscodeCapabilities Server)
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

/// <summary>Eingabe des Deciders. <see cref="Version"/> mit <c>Files</c> und deren <c>Streams</c> geladen.</summary>
public sealed record PlaybackDecisionInput(
    PlaybackContext Context,
    MediaVersion Version,
    DeviceProfile Profile,
    Guid? AudioStreamId,
    Guid? SubtitleStreamId);

/// <summary>Zustand einer Session aus Sicht der API (D30, D35).</summary>
public enum SessionState
{
    Active,
    Dormant,
    Ended,
}

/// <summary>
/// <c>GET /sessions/{id}</c> (D35): nach jedem Abspielfehler fragt der Client hier. <see cref="BlockedBy"/> = <c>limit</c>,
/// wenn die Session ruhend über einem Limit liegt. Eine beendete Session bleibt bis <c>Playback:StreamIdleHours</c>
/// mit <see cref="EndReason"/> abfragbar, auch wenn ihre Zeile schon gelöscht ist (D81, M-6).
/// </summary>
public sealed record SessionView(Guid Id, Guid ItemId, PlaybackMode Mode, SessionState State, SessionEndReason? EndReason = null, string? BlockedBy = null)
{
    public const string BlockedByLimit = "limit";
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

/// <summary>Start oder Ersetzen über <see cref="ISessionRegistry.StartOrReplaceAsync"/> (D81, B-8).</summary>
public sealed record PlaybackStart(
    Guid UserId,
    Guid DeviceId,
    Guid ItemId,
    Guid MediaVersionId,
    PlaybackDecision Decision,
    bool IsRemote,
    long? PositionTicks,
    Guid? SessionId);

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

/// <summary>Fehler eines Wiedergabe-Vorgangs: Status, <c>code</c> (<see cref="PlaybackErrors"/>) und englischer Titel.</summary>
public sealed record PlaybackFailure(int Status, string Code, string Message);

/// <summary>Wert oder Fehler.</summary>
public sealed record PlaybackResult<T>(T? Value, PlaybackFailure? Failure = null)
{
    public static PlaybackResult<T> Ok(T value) => new(value);

    public static PlaybackResult<T> Fail(int status, string code, string message) => new(default, new PlaybackFailure(status, code, message));

    public static PlaybackResult<T> Fail(PlaybackFailure failure) => new(default, failure);
}

/// <summary>Ein Fortschritt, an die <see cref="IPlaybackProgressSink"/>s nach dem Register (D81, H-1).</summary>
public sealed record PlaybackProgress(Guid SessionId, Guid UserId, Guid ItemId, long PositionTicks, bool Paused, bool Stopped);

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
