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

    public TimeSpan? Runtime { get; set; }

    public DateTimeOffset? RemovedAt { get; set; }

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
}

public enum MediaStreamType
{
    Video,
    Audio,
    Subtitle,
}
