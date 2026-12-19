namespace Snugshelf.Core.Entities;

/// <summary>
/// Eine Version eines Items (z. B. 1080p und 4K). Mit <see cref="RemovedAt"/> bleibt sie nur als Grabstein für Sessions
/// und Kandidaten, dieselbe Transaktion löscht ihre Dateien (DATA_MODEL, D53).
/// </summary>
public sealed class MediaVersion : Entity
{
    public Guid ItemId { get; set; }

    public string? Name { get; set; }

    public string? Container { get; set; }

    /// <summary>Bit/s.</summary>
    public long? Bitrate { get; set; }

    public int? Width { get; set; }

    public int? Height { get; set; }

    /// <summary><c>SDR</c>, <c>HDR10</c>, <c>HLG</c>, <c>DV</c> …</summary>
    public string? VideoRange { get; set; }

    /// <summary>Bei mehreren Teilen die Summe ihrer Laufzeiten (D88).</summary>
    public TimeSpan? Runtime { get; set; }

    public DateTimeOffset? RemovedAt { get; set; }

    /// <summary>
    /// Vorschaubilder unter <c>{Paths:Cache}/trickplay/{Id}</c> (D126): <c>null</c> = noch nicht erzeugt, <c>0</c> = ohne
    /// Laufzeit oder gescheitert (kein erneuter Versuch, bis sich <see cref="TrickplaySource"/> ändert oder ein Admin neu baut).
    /// </summary>
    public int? TrickplayCount { get; set; }

    public DateTimeOffset? TrickplayAt { get; set; }

    /// <summary>Datei, Größe und mtime der Quelle beim Erzeugen (<c>TrickplaySources.Of</c>), eine Änderung erzeugt neu.</summary>
    public string? TrickplaySource { get; set; }

    public List<MediaFile> Files { get; } = [];
}

/// <summary>Eine Datei einer Version. <see cref="Path"/> ist eindeutig, Discover vergleicht Pfad, Größe und MTime.</summary>
public sealed class MediaFile : Entity
{
    public const int MaxPathLength = 2048;

    public Guid MediaVersionId { get; set; }

    /// <summary>
    /// Ordner, unter dem die Datei liegt. <c>null</c>, wenn der Ordner aus der Bibliothek entfernt wurde (FK <c>SET NULL</c>):
    /// Die Datei bleibt dann mit <see cref="MissingSince"/> stehen (ARCHITECTURE §5).
    /// </summary>
    public Guid? LibraryFolderId { get; set; }

    public required string Path { get; set; }

    public long Size { get; set; }

    public DateTimeOffset MTime { get; set; }

    public string? Hash { get; set; }

    public DateTimeOffset? MissingSince { get; set; }

    /// <summary>
    /// Teil einer mehrteiligen Version (<c>cd1</c>, <c>part2</c>, D88), <c>null</c> = die Datei ist die ganze Version. Je Version
    /// eindeutig, abgespielt wird in dieser Reihenfolge.
    /// </summary>
    public int? PartNumber { get; set; }

    /// <summary>Laufzeit dieser Datei (ffprobe). <see cref="MediaVersion.Runtime"/> ist die Summe über die Teile (D88).</summary>
    public TimeSpan? Runtime { get; set; }

    /// <summary>Set once chapters were probed, so the backfill does not probe files without chapters again.</summary>
    public DateTimeOffset? ChaptersProbedAt { get; set; }

    public List<MediaStream> Streams { get; } = [];
}

/// <summary>Eine Spur einer Datei (ffprobe) oder ein externer Untertitel (<see cref="ExternalPath"/>).</summary>
public sealed class MediaStream : Entity
{
    public Guid MediaFileId { get; set; }

    public int Index { get; set; }

    public MediaStreamType Type { get; set; }

    public string? Codec { get; set; }

    /// <summary>BCP-47 bzw. ISO 639 wie von ffprobe oder aus dem Dateinamen (<c>.de.srt</c>).</summary>
    public string? Language { get; set; }

    public string? Title { get; set; }

    public int? Channels { get; set; }

    public bool IsDefault { get; set; }

    public bool IsForced { get; set; }

    /// <summary>Pfad der externen Untertiteldatei, leer bei Spuren im Container.</summary>
    public string? ExternalPath { get; set; }

    /// <summary>
    /// Index der Spur in der externen Datei (FFmpeg-Stream), leer = 0. Nur eine VobSub-<c>.idx</c> trägt mehrere Sprachen,
    /// je <c>id:</c>-Zeile eine Spur (D88 Nachzug 2).
    /// </summary>
    public int? ExternalStreamIndex { get; set; }

    /// <summary>
    /// Profil einer Videospur wie von ffprobe (<c>High</c>, <c>High 10</c>, <c>Main 10</c>), leer = unbekannt (M3 Welle 0b,
    /// Review 2026-11-23 B-4). Bestand vor der Migration bleibt leer, bis die Datei neu analysiert wird.
    /// </summary>
    public string? Profile { get; set; }

    /// <summary>Level einer Videospur als ffprobe-Zahl (H.264 <c>41</c> = 4.1, HEVC <c>153</c> = 5.1), leer = unbekannt.</summary>
    public int? Level { get; set; }

    /// <summary>Bittiefe einer Videospur (8, 10, 12), leer = unbekannt.</summary>
    public int? BitDepth { get; set; }

    /// <summary>
    /// Breite einer Videospur in Pixeln, leer = unbekannt, <c>0</c> = analysiert ohne Wert (D88 Nachzug: Teile mit anderer
    /// Auflösung lassen sich nicht per Copy verketten). Bestand mehrteiliger Versionen trägt <c>stream-details</c> nach.
    /// </summary>
    public int? Width { get; set; }

    /// <summary>Höhe einer Videospur in Pixeln, leer = unbekannt.</summary>
    public int? Height { get; set; }

    /// <summary>
    /// Abtastrate einer Audiospur in Hz, leer = unbekannt, <c>0</c> = analysiert ohne Wert (D88 Nachzug 2: Teile mit anderer
    /// Kanalzahl oder Abtastrate lassen sich nicht per Copy verketten). Bestand mehrteiliger Versionen trägt <c>stream-details</c> nach.
    /// </summary>
    public int? SampleRate { get; set; }

    /// <summary>
    /// Bildrate einer Videospur in Bildern je Sekunde (ffprobe <c>avg_frame_rate</c>, sonst <c>r_frame_rate</c>), leer =
    /// unbekannt, <c>0</c> = analysiert ohne Wert (D89: MicroDVD-Untertitel zählen in Bildern, ohne Kopfzeile rechnet
    /// FFmpeg sonst mit 23,976). Bestand mit externer MicroDVD-Datei trägt <c>stream-details</c> nach.
    /// </summary>
    public double? FrameRate { get; set; }
}

public enum MediaStreamType
{
    Video,
    Audio,
    Subtitle,
}
