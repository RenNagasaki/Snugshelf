using System.Collections.Concurrent;
using Serilog.Core;
using Serilog.Events;

namespace Snugshelf.Server.Tests;

/// <summary>Hält jedes Log-Event fest. Auch in Snugshelf.IntegrationTests eingebunden (verlinkte Datei).</summary>
public sealed class CapturingSink : ILogEventSink
{
    private readonly ConcurrentQueue<LogEvent> _events = new();

    public IReadOnlyList<LogEvent> Events => [.. _events];

    public void Emit(LogEvent logEvent) => _events.Enqueue(logEvent);

    /// <summary>Gerenderte Nachricht und alle Eigenschaften als ein Text je Event, für Suchen nach Geheimnissen.</summary>
    public IEnumerable<string> RenderedWithProperties() =>
        Events.Select(e =>
            e.RenderMessage(System.Globalization.CultureInfo.InvariantCulture) + " | "
            + string.Join(" | ", e.Properties.Select(p => $"{p.Key}={p.Value}")));
}
