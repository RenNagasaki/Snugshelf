using System.Diagnostics.Metrics;

namespace Snugshelf.Addons.Fixtures.Full;

/// <summary>The registered meter; <c>whoami</c> counts its calls on it.</summary>
internal sealed class FullMetrics : IDisposable
{
    private readonly Meter _meter;

    public FullMetrics(string meterName)
    {
        MeterName = meterName;
        _meter = new Meter(meterName);
        Requests = _meter.CreateCounter<long>("requests");
    }

    public string MeterName { get; }

    public Counter<long> Requests { get; }

    public void Dispose() => _meter.Dispose();
}
