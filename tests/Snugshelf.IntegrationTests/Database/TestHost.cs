using System.Diagnostics;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Serilog.Core;
using Snugshelf.Server;
using Snugshelf.Server.Configuration;
using Snugshelf.Server.Startup;
using Snugshelf.Server.Tests;

namespace Snugshelf.IntegrationTests.Database;

/// <summary>
/// Der echte Host (<see cref="SnugshelfHost"/>) auf einem TestServer, ohne <c>Program</c>: Die Tests rufen die
/// Startschritte selbst und sehen ihren Exit-Code. Nur nach grünem Start läuft der Host (Health, Monitor).
/// </summary>
public sealed class TestHost : IAsyncDisposable
{
    private readonly WebApplication _app;
    private bool _started;
    private string? _ownedRoot;
    private string? _kind;
    private int _stopRecorded;

    private TestHost(WebApplication app, CapturingSink logs)
    {
        _app = app;
        Logs = logs;
    }

    public CapturingSink Logs { get; }

    public int ExitCode { get; private set; } = -1;

    public IServiceProvider Services => _app.Services;

    public string Messages => string.Join(Environment.NewLine, Logs.RenderedWithProperties());

    public static async Task<TestHost> StartAsync(string root, IReadOnlyDictionary<string, string?> settings, CancellationToken cancellationToken,
        Action<IServiceCollection>? configureServices = null)
    {
        ArgumentNullException.ThrowIfNull(settings);
        var startedUtc = DateTime.UtcNow;
        var begin = Stopwatch.GetTimestamp();
        long? built = null, startupDone = null, started = null;
        var kind = settings.GetValueOrDefault("Database:Provider");
        try
        {
            // Without reload watchers on the default config files: on macOS each host started FSEvents watchers (up to 2.5 s).
            var builder = WebApplication.CreateBuilder(new WebApplicationOptions
            {
                EnvironmentName = "Production",
                Args = ["--hostBuilder:reloadConfigOnChange=false"],
            });
            builder.WebHost.UseTestServer();
            builder.Configuration.Sources.Clear();
            builder.Configuration.AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Paths:Config"] = Path.Combine(root, "config"),
                ["Paths:Cache"] = Path.Combine(root, "cache"),
                ["Paths:Transcode"] = Path.Combine(root, "transcode"),
            });
            builder.Configuration.AddInMemoryCollection(settings);
            builder.AddSnugshelf();
            var logs = new CapturingSink();
            builder.Services.AddSingleton<ILogEventSink>(logs);
            builder.Services.AddFastPasswordHashing();
            configureServices?.Invoke(builder.Services);

            var app = builder.Build();
            built = Stopwatch.GetTimestamp();
            TestRunTimings.HostBuilt();
            app.UseSnugshelf();
            var host = new TestHost(app, logs) { _kind = kind };
            host.ExitCode = await StartupSequence.RunAsync(app.Services, cancellationToken);
            startupDone = Stopwatch.GetTimestamp();
            if (host.ExitCode == ExitCodes.Ok)
            {
                await app.StartAsync(cancellationToken);
                started = Stopwatch.GetTimestamp();
                host._started = true;
            }
            return host;
        }
        finally
        {
            TestRunTimings.HostStarted(startedUtc, kind, begin, built, startupDone, started);
        }
    }

    /// <summary>Host mit eigenem, am Ende gelöschtem Ordner (für Tests ohne <see cref="TestDatabase"/>).</summary>
    public static async Task<TestHost> StartInTempAsync(IReadOnlyDictionary<string, string?> settings, CancellationToken cancellationToken)
    {
        var root = Path.Combine(Path.GetTempPath(), "snugshelf-it", Guid.NewGuid().ToString("N"));
        var host = await StartAsync(root, settings, cancellationToken);
        host._ownedRoot = root;
        return host;
    }

    public HttpClient CreateClient() => _app.GetTestClient();

    public async ValueTask DisposeAsync()
    {
        var stoppedUtc = DateTime.UtcNow;
        var begin = Stopwatch.GetTimestamp();
        try
        {
            if (_started)
                await _app.StopAsync();
            await _app.DisposeAsync();
        }
        finally
        {
            if (Interlocked.Exchange(ref _stopRecorded, 1) == 0)
                TestRunTimings.HostStopped(stoppedUtc, _kind, begin);
        }
        if (_ownedRoot is not null && Directory.Exists(_ownedRoot))
            Directory.Delete(_ownedRoot, recursive: true);
    }
}
