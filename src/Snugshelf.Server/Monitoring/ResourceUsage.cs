namespace Snugshelf.Server.Monitoring;

/// <summary>
/// <c>GET /system/resources</c> (D118): Verlauf der letzten <see cref="ResourceMonitor.Capacity"/> Messungen im Takt
/// <see cref="IntervalSeconds"/>, ältester zuerst. CPU in Prozent aller Kerne, die der Prozess nutzen darf
/// (<see cref="CpuCores"/>, folgt einer Container-Grenze), RAM gegen <see cref="MemoryLimitBytes"/>. Snugshelf heißt der
/// Server samt seiner FFmpeg-Prozesse. Die GPU-Werte gelten für das ganze Gerät, <see cref="GpuUnavailable"/> nennt den
/// Grund, wenn es keine gibt (<see cref="GpuUnavailableReasons"/>).
/// </summary>
public sealed record ResourceUsageView(
    int IntervalSeconds,
    int CpuCores,
    long MemoryLimitBytes,
    GpuView? Gpu,
    string? GpuUnavailable,
    IReadOnlyList<ResourceSample> Samples);

/// <summary>Name und Speicher der ersten GPU, die <c>nvidia-smi</c> meldet.</summary>
public sealed record GpuView(string Name, long MemoryTotalBytes);

/// <summary>
/// Eine Messung. Gesendete Bytes je Sekunde getrennt nach lokal und entfernt (<c>Http:LocalNetworks</c>, wie die Limits),
/// gezählt sind alle Antworten von Snugshelf. GPU-Felder sind <c>null</c>, solange es keinen Wert gibt.
/// </summary>
public sealed record ResourceSample(
    DateTimeOffset At,
    double CpuPercent,
    long MemoryBytes,
    long SentLocalBytesPerSecond,
    long SentRemoteBytesPerSecond,
    double? GpuPercent,
    double? GpuEncoderPercent,
    double? GpuDecoderPercent,
    long? GpuMemoryBytes);

/// <summary>Werte von <see cref="ResourceUsageView.GpuUnavailable"/>.</summary>
public static class GpuUnavailableReasons
{
    /// <summary><c>Transcode:Hardware</c> ist <c>none</c>.</summary>
    public const string NotConfigured = "notConfigured";

    /// <summary>VAAPI und QSV: ohne privilegierte Werkzeuge gibt es keine Auslastung.</summary>
    public const string Unsupported = "unsupported";

    /// <summary>NVENC, aber <c>nvidia-smi</c> fehlt, scheitert oder liefert seit einer Weile nichts.</summary>
    public const string Unavailable = "unavailable";
}
