using System.Collections.Concurrent;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Serilog.Core;
using Serilog.Events;

namespace Snugshelf.Server.Tests;

/// <summary>Host im Speicher mit eigenen Ordnern und einer Senke, die jedes Log-Event festhält.</summary>
public sealed class SnugshelfFactory : WebApplicationFactory<Program>
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "snugshelf-tests", Guid.NewGuid().ToString("N"));

    public CapturingSink Logs { get; } = new();

    public string ConfigPath => Path.Combine(_root, "config");

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.ConfigureAppConfiguration(c => c.AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Paths:Config"] = ConfigPath,
            ["Paths:Cache"] = Path.Combine(_root, "cache"),
            ["Paths:Transcode"] = Path.Combine(_root, "transcode"),
        }));
        builder.ConfigureTestServices(s => s.AddSingleton<ILogEventSink>(Logs));
    }

    protected override void Dispose(bool disposing)
    {
        base.Dispose(disposing);
        if (disposing && Directory.Exists(_root))
            Directory.Delete(_root, recursive: true);
    }
}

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
