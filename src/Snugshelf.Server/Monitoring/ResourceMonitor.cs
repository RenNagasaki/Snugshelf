using Microsoft.Extensions.Hosting;
using Snugshelf.Server.Startup;

namespace Snugshelf.Server.Monitoring;

/// <summary>Was <c>GET /system/resources</c> liefert (D118).</summary>
public interface IResourceMonitor
{
    ResourceUsageView Snapshot();
}

/// <summary>
/// Misst alle <see cref="Interval"/> CPU und RAM des Servers samt FFmpeg-Prozessen, die gesendeten Bytes und die GPU
/// und hält die letzten <see cref="Capacity"/> Messungen nur im Speicher (D118: nach einem Neustart leer, keine DB-Last).
/// Die erste Messung legt nur die Basis für die Raten. Misst erst nach den Startschritten, die FFmpeg-Prozesse kommen
/// als Funktion, weil der OpenAPI-Export den Host ohne gültige Einstellungen baut (kein Transcode-Manager).
/// </summary>
public sealed class ResourceMonitor(
    IProcessUsageProbe processes, IGpuProbe gpu, TrafficCounter traffic, Func<IReadOnlyList<int>> childProcessIds,
    StartupCompletion startup, TimeProvider time)
    : BackgroundService, IResourceMonitor
{
    public static readonly TimeSpan Interval = TimeSpan.FromSeconds(2);

    /// <summary>10 Minuten bei 2 s.</summary>
    public const int Capacity = 300;

    private readonly Lock _gate = new();
    private readonly CpuTimeTracker _cpu = new();
    private readonly Queue<ResourceSample> _samples = new(Capacity);
    private long? _lastTimestamp;
    private long _lastLocal;
    private long _lastRemote;

    /// <summary>Kerne, die der Prozess nutzen darf (folgt einer Container-Grenze und <c>DOTNET_PROCESSOR_COUNT</c>).</summary>
    public static int CpuCores => Environment.ProcessorCount;

    /// <summary>Speicher, den der Prozess nutzen darf (Container-Grenze, sonst der physische).</summary>
    public static long MemoryLimitBytes => GC.GetGCMemoryInfo().TotalAvailableMemoryBytes;

    public ResourceUsageView Snapshot()
    {
        var (reading, unavailable) = gpu.Current;
        var gpuView = reading is null ? null : new GpuView(reading.Name, reading.MemoryTotalBytes ?? 0);
        lock (_gate)
        {
            return new ResourceUsageView((int)Interval.TotalSeconds, CpuCores, MemoryLimitBytes, gpuView, unavailable, [.. _samples]);
        }
    }

    /// <summary>Eine Messung (der Dienst ruft sie im Takt, Tests direkt).</summary>
    public void Sample()
    {
        var usage = processes.Read(childProcessIds());
        var (reading, _) = gpu.Current;
        var local = traffic.SentLocal;
        var remote = traffic.SentRemote;
        lock (_gate)
        {
            var now = time.GetTimestamp();
            var used = _cpu.Advance(usage.CpuTimes);
            var elapsed = _lastTimestamp is { } last ? time.GetElapsedTime(last, now) : TimeSpan.Zero;
            var sentLocal = local - _lastLocal;
            var sentRemote = remote - _lastRemote;
            _lastTimestamp = now;
            _lastLocal = local;
            _lastRemote = remote;
            if (used is not { } cpuTime || elapsed <= TimeSpan.Zero)
                return;

            var cpuPercent = Math.Clamp(cpuTime / elapsed / CpuCores * 100, 0, 100);
            if (_samples.Count == Capacity)
                _samples.Dequeue();
            _samples.Enqueue(new ResourceSample(time.GetUtcNow(), Math.Round(cpuPercent, 1), usage.MemoryBytes,
                PerSecond(sentLocal, elapsed), PerSecond(sentRemote, elapsed),
                reading?.Percent, reading?.EncoderPercent, reading?.DecoderPercent, reading?.MemoryUsedBytes));
        }
    }

    private static long PerSecond(long bytes, TimeSpan elapsed) => (long)Math.Round(Math.Max(0, bytes) / elapsed.TotalSeconds);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        try
        {
            await startup.Completed.WaitAsync(stoppingToken).ConfigureAwait(false);
            // Ein Timer je Runde statt PeriodicTimer: Springt die Uhr (FakeTimeProvider in Tests), holt PeriodicTimer jede
            // verpasste Periode einzeln nach, bei 91 Tagen 3,9 Mio. Messungen.
            while (!stoppingToken.IsCancellationRequested)
            {
                Sample();
                await Task.Delay(Interval, time, stoppingToken).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
        }
    }
}
