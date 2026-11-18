using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Serilog.Core;

namespace Snugshelf.Server.Tests;

/// <summary>
/// Host im Speicher mit eigenen Ordnern und einer Senke, die jedes Log-Event festhält. Datenbank: SQLite im eigenen
/// Ordner. Achtung: Unter <c>WebApplicationFactory</c> läuft <c>Program</c> weiter und führt die Startschritte selbst
/// aus. Tests der Startschritte bauen den Host deshalb ohne die Fabrik (Snugshelf.IntegrationTests, <c>TestHost</c>).
/// </summary>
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
            ["Database:Provider"] = "sqlite",
            ["Database:SqlitePath"] = Path.Combine(ConfigPath, "data", "snugshelf.db"),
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
