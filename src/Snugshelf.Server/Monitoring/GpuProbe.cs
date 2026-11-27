using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Snugshelf.Server.Configuration;
using Snugshelf.Streaming.Transcoding;

namespace Snugshelf.Server.Monitoring;

/// <summary>Eine Zeile von <c>nvidia-smi</c>: Auslastung in Prozent, Speicher in Bytes. <c>[N/A]</c> wird <c>null</c>.</summary>
public sealed record GpuReading(string Name, double? Percent, double? EncoderPercent, double? DecoderPercent, long? MemoryUsedBytes, long? MemoryTotalBytes);

/// <summary>Letzte GPU-Messung oder der Grund, warum es keine gibt (<see cref="GpuUnavailableReasons"/>).</summary>
public interface IGpuProbe
{
    (GpuReading? Reading, string? Unavailable) Current { get; }
}

/// <summary>
/// Liest bei <c>Transcode:Hardware=nvenc</c> die erste GPU über einen dauerhaft laufenden
/// <c>nvidia-smi --query-gpu … -lms 2000</c> (ein Prozess statt einem je Messung). Im Container braucht das die
/// Treiber-Fähigkeit <c>utility</c> (<c>NVIDIA_DRIVER_CAPABILITIES</c>). Endet der Prozess, startet er nach einer Minute
/// neu, fehlt das Programm, bleibt es bei <see cref="GpuUnavailableReasons.Unavailable"/>.
/// </summary>
public sealed class NvidiaSmiGpuProbe(SettingsLoadResult settings, TimeProvider time, ILogger<NvidiaSmiGpuProbe> log) : BackgroundService, IGpuProbe
{
    private const string Query = "index,name,utilization.gpu,utilization.encoder,utilization.decoder,memory.used,memory.total";
    private static readonly TimeSpan Stale = TimeSpan.FromSeconds(10);
    private static readonly TimeSpan Restart = TimeSpan.FromMinutes(1);

    private readonly Lock _gate = new();
    private GpuReading? _reading;
    private DateTimeOffset _readAt;

    private string Hardware => settings.Settings?.Transcode.Hardware ?? HardwareKinds.None;

    public (GpuReading? Reading, string? Unavailable) Current
    {
        get
        {
            switch (Hardware)
            {
                case HardwareKinds.Nvenc:
                    break;
                case HardwareKinds.None:
                    return (null, GpuUnavailableReasons.NotConfigured);
                default:
                    return (null, GpuUnavailableReasons.Unsupported);
            }
            lock (_gate)
            {
                return _reading is not null && time.GetUtcNow() - _readAt <= Stale ? (_reading, null) : (null, GpuUnavailableReasons.Unavailable);
            }
        }
    }

    /// <summary>Eine CSV-Zeile ohne Kopf und Einheiten, sonst <c>null</c>. Nur GPU 0 zählt.</summary>
    public static GpuReading? Parse(string? line)
    {
        if (string.IsNullOrWhiteSpace(line))
            return null;
        var parts = line.Split(',', StringSplitOptions.TrimEntries);
        if (parts.Length != 7 || parts[0] != "0" || parts[1] == "")
            return null;
        static double? Percent(string value) =>
            double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out var v) && v >= 0 ? Math.Min(v, 100) : null;
        static long? Mebibytes(string value) =>
            long.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var v) && v >= 0 ? v * 1024 * 1024 : null;
        return new GpuReading(parts[1], Percent(parts[2]), Percent(parts[3]), Percent(parts[4]), Mebibytes(parts[5]), Mebibytes(parts[6]));
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (Hardware != HardwareKinds.Nvenc)
            return;
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await ReadAsync(stoppingToken).ConfigureAwait(false);
            }
            catch (Win32Exception e)
            {
                log.LogWarning("nvidia-smi is not available, the dashboard shows no GPU usage: {Message}", e.Message);
                return;
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                return;
            }
            log.LogInformation("nvidia-smi ended, restarting in {Delay}", Restart);
            await Task.Delay(Restart, time, stoppingToken).ConfigureAwait(false);
        }
    }

    private async Task ReadAsync(CancellationToken cancellationToken)
    {
        var start = new ProcessStartInfo("nvidia-smi")
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
        };
        foreach (var argument in new[] { "--query-gpu=" + Query, "--format=csv,noheader,nounits", "-lms", "2000" })
            start.ArgumentList.Add(argument);
        using var process = Process.Start(start) ?? throw new Win32Exception("nvidia-smi did not start");
        process.ErrorDataReceived += (_, _) => { };
        process.BeginErrorReadLine();
        try
        {
            while (await process.StandardOutput.ReadLineAsync(cancellationToken).ConfigureAwait(false) is { } line)
            {
                if (Parse(line) is not { } reading)
                    continue;
                lock (_gate)
                {
                    _reading = reading;
                    _readAt = time.GetUtcNow();
                }
            }
        }
        finally
        {
            if (!process.HasExited)
                process.Kill();
        }
    }
}
