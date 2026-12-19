using System.ComponentModel;
using System.Diagnostics;

namespace Snugshelf.Server.Monitoring;

/// <summary>Verbrauchte CPU-Zeit je Prozess-ID und der Arbeitsspeicher aller zusammen.</summary>
public sealed record ProcessUsage(IReadOnlyDictionary<int, TimeSpan> CpuTimes, long MemoryBytes);

/// <summary>Liest CPU-Zeit und Speicher des eigenen Prozesses und der übergebenen Kindprozesse (Systemgrenze, in Tests ersetzt).</summary>
public interface IProcessUsageProbe
{
    ProcessUsage Read(IReadOnlyList<int> childProcessIds);
}

public sealed class ProcessUsageProbe : IProcessUsageProbe
{
    public ProcessUsage Read(IReadOnlyList<int> childProcessIds)
    {
        ArgumentNullException.ThrowIfNull(childProcessIds);
        var cpu = new Dictionary<int, TimeSpan>();
        long memory;
        using (var self = Process.GetCurrentProcess())
        {
            cpu[self.Id] = self.TotalProcessorTime;
            memory = self.WorkingSet64;
        }
        foreach (var id in childProcessIds)
        {
            try
            {
                using var child = Process.GetProcessById(id);
                cpu[id] = child.TotalProcessorTime;
                memory += child.WorkingSet64;
            }
            catch (Exception e) when (e is ArgumentException or InvalidOperationException or Win32Exception or NotSupportedException)
            {
                // Zwischen Liste und Lesen beendet.
            }
        }
        return new ProcessUsage(cpu, memory);
    }
}

/// <summary>
/// CPU-Zeit seit der letzten Messung über wechselnde Prozesse: je ID die Differenz zur letzten Messung, eine neue ID
/// zählt mit ihrer ganzen Zeit (sie startete nach der letzten Messung). Was ein beendeter Prozess seit der letzten
/// Messung verbrauchte, fehlt. Die erste Messung legt nur die Basis.
/// </summary>
public sealed class CpuTimeTracker
{
    private Dictionary<int, TimeSpan>? _last;

    /// <summary>Verbrauch seit der letzten Messung, bei der ersten <c>null</c>.</summary>
    public TimeSpan? Advance(IReadOnlyDictionary<int, TimeSpan> current)
    {
        ArgumentNullException.ThrowIfNull(current);
        var last = _last;
        _last = new Dictionary<int, TimeSpan>(current);
        if (last is null)
            return null;
        var used = TimeSpan.Zero;
        foreach (var (id, time) in current)
        {
            var delta = last.TryGetValue(id, out var before) ? time - before : time;
            if (delta > TimeSpan.Zero)
                used += delta;
        }
        return used;
    }
}
