namespace Snugshelf.Core.Entities;

/// <summary>
/// The technical session of a playback, live and ended, never history (DATA_MODEL, D30, D35, D80). Stores the decision
/// (<see cref="Mode"/>, <see cref="Decision"/>, <see cref="IsRemote"/>) so a restart (D32) and <c>decide</c> with
/// <c>sessionId</c> need no memory. At most one open session per device plus at most one open
/// <see cref="PlaybackSessionRole.Preloaded"/> one (two partial unique indexes on <see cref="DeviceId"/>, D136). No client
/// IP (memory only, D80).
/// </summary>
public sealed class PlaybackSession : Entity, IVersioned
{
    /// <summary>Obergrenze für <see cref="Decision"/> (JSON-Text, Schema in M3 Welle 0b).</summary>
    public const int MaxDecisionLength = 4000;

    public Guid UserId { get; set; }

    /// <summary>FK <c>RESTRICT</c> (D57): Der Löschschritt und <c>housekeeping</c> räumen Sessions vor den Devices ab.</summary>
    public Guid DeviceId { get; set; }

    /// <summary>FK <c>RESTRICT</c>: nur über die Teilnehmer der harten Löschung und des Zusammenführens.</summary>
    public Guid ItemId { get; set; }

    /// <summary>FK <c>RESTRICT</c>: ein Grabstein bleibt, solange eine Session auf ihn zeigt.</summary>
    public Guid MediaVersionId { get; set; }

    public PlaybackMode Mode { get; set; }

    /// <summary>
    /// Die Entscheidung als JSON (Spur-IDs, <c>Burn</c>, Ziel-Codecs, Bitrate, Begründungen). Spur-IDs ohne FK, weil
    /// <c>MediaStream</c>-Zeilen mit einem Grabstein wegfallen. <c>/files</c> und <c>/subtitles</c> prüfen sie gegen die Version.
    /// </summary>
    public string? Decision { get; set; }

    /// <summary>Von <c>decide</c> über <c>Http:TrustedProxies</c> und <c>Http:LocalNetworks</c> bestimmt (<c>MaxRemoteBitrate</c>).</summary>
    public bool IsRemote { get; set; }

    /// <summary>Letzter gemeldeter Fortschritt (Aktivität, Neustart), über den Schreibpuffer.</summary>
    public long PositionTicks { get; set; }

    public DateTimeOffset StartedAt { get; set; }

    /// <summary>Letzter Progress oder Medien-Abruf, über den Schreibpuffer. Aktiv/ruhend folgt daraus (D30).</summary>
    public DateTimeOffset LastStreamedAt { get; set; }

    /// <summary>Setzt der erste Progress mit <c>paused: true</c>, <c>paused: false</c> löscht es (D32).</summary>
    public DateTimeOffset? PausedSince { get; set; }

    /// <summary>Geschlossen wird nur per bedingtem Update <c>WHERE EndedAt IS NULL</c>, der erste Grund gewinnt.</summary>
    public DateTimeOffset? EndedAt { get; set; }

    public SessionEndReason? EndReason { get; set; }

    /// <summary>Live TV channel of this session, FK <c>SET NULL</c> (LIVE_TV, D136).</summary>
    public Guid? ChannelId { get; set; }

    /// <summary>Live HLS viewer id of the <c>l1</c> token, persisted so a restart keeps the token valid.</summary>
    public Guid? ViewerId { get; set; }

    public PlaybackSessionRole Role { get; set; }

    public long Version { get; set; }
}

/// <summary>Wie eine Session ausgeliefert wird (als Text gespeichert).</summary>
public enum PlaybackMode
{
    DirectPlay,
    Remux,
    Transcode,

    /// <summary>Live TV viewer of a shared channel run, never its own transcode.</summary>
    Live,
}

/// <summary>Warum eine Session endete (D35, als Text gespeichert).</summary>
public enum SessionEndReason
{
    /// <summary><c>DELETE /sessions/{id}</c> (Player, anderes Device des Users oder Admin).</summary>
    Stopped,

    /// <summary>Ohne Aktivität seit <c>Playback:StreamIdleHours</c> (Timer <c>session-timeout</c>).</summary>
    Timeout,

    /// <summary>Neue Session desselben Devices.</summary>
    Replaced,

    /// <summary>Widerruf: Sperre, Generation, Reuse-Erkennung, Device, gelöschter User oder Item (D41, D80).</summary>
    Revoked,

    /// <summary>A Live TV session passed a program boundary; the next session of the device took over.</summary>
    Advanced,
}

/// <summary>
/// Spurwahl eines Users je Serie (PLAYBACK „Spurwahl“, D80). Schlüssel <c>(UserId, ShowId)</c>, FK <c>ShowId</c>
/// <c>CASCADE</c> (Bestandteil der Serie), <c>UserId</c> <c>RESTRICT</c> (Löschschritt). Beim Zusammenführen gewinnt die
/// Zeile am Ziel. Wer sie schreibt, legt M3 Welle 0b fest.
/// </summary>
public sealed class UserShowPrefs
{
    /// <summary>ISO 639-2/B (wie <c>MediaStream.Language</c>).</summary>
    public const int MaxLanguageLength = 8;

    public Guid UserId { get; set; }

    public Guid ShowId { get; set; }

    public string? AudioLang { get; set; }

    public SubtitleMode? SubtitleMode { get; set; }

    /// <summary>Untertitelsprache der Serie, ISO 639-2/B (D83).</summary>
    public string? SubtitleLang { get; set; }
}

/// <summary>Untertitelmodus (PLAYBACK „Spurwahl“, D81, als Text gespeichert).</summary>
public enum SubtitleMode
{
    Off,
    Forced,
    Always,
    ForeignAudio,
}
