using System.Diagnostics;
using System.Net;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.AspNetCore.Server.Kestrel.Core;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Configuration.Memory;
using Microsoft.Extensions.DependencyInjection;
using Serilog.Core;
using Snugshelf.Addons.Abstractions.LibraryTypes;
using Snugshelf.Core.Data;
using Snugshelf.Server;
using Snugshelf.Server.Configuration;
using Snugshelf.Server.Http;
using Snugshelf.Server.Startup;
using Snugshelf.Server.Tests;
using Snugshelf.Tests.Shared.FirstParty;

namespace Snugshelf.IntegrationTests.Database;

/// <summary>
/// Der echte Host (<see cref="SnugshelfHost"/>) auf einem TestServer, ohne <c>Program</c>: Die Tests rufen die
/// Startschritte selbst und sehen ihren Exit-Code. Nur nach grünem Start läuft der Host (Health, Monitor).
/// With the setting <see cref="LoopbackSetting"/> = <c>true</c> the host listens with Kestrel on a free loopback port
/// instead (for clients outside the process, such as FFmpeg): <see cref="BaseAddress"/> is the bound address and
/// <see cref="CreateClient"/> a real <see cref="HttpClient"/> on it that does not follow redirects.
/// The first-party bundle is <see cref="TestFirstPartyBundle.Default"/> unless <c>configureServices</c> replaces it, and
/// its HTTP clients that would call a service reach nothing unless <c>configureServices</c> gives them a handler.
/// </summary>
public sealed class TestHost : IAsyncDisposable
{
    public const string LoopbackSetting = "Test:Loopback";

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

    /// <summary>The bound address in loopback mode (e.g. <c>http://127.0.0.1:54321</c>), else null.</summary>
    public Uri? BaseAddress { get; private set; }

    public string Messages => string.Join(Environment.NewLine, Logs.RenderedWithProperties());

    /// <param name="extraLibraryTypes">
    /// Contract library types registered as built-ins after the video types (D165 role tests with test library types).
    /// </param>
    public static async Task<TestHost> StartAsync(string root, IReadOnlyDictionary<string, string?> settings, CancellationToken cancellationToken,
        Action<IServiceCollection>? configureServices = null, IReadOnlyList<ILibraryType>? extraLibraryTypes = null)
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
            var loopback = string.Equals(settings.GetValueOrDefault(LoopbackSetting), "true", StringComparison.OrdinalIgnoreCase);
            if (!loopback)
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
            builder.Services.UseFirstPartyBundle(TestFirstPartyBundle.Default);
            builder.Services.AddOfflineFirstPartyClients();
            if (loopback)
            {
                foreach (var setup in builder.Services.Where(d => d.ImplementationType == typeof(KestrelSetup)).ToList())
                    builder.Services.Remove(setup);
                builder.Services.Configure<KestrelServerOptions>(o => o.Listen(IPAddress.Loopback, 0));
            }
            foreach (var type in extraLibraryTypes ?? [])
                builder.Services.AddSingleton(type);
            configureServices?.Invoke(builder.Services);
            // First source, so the settings of the test itself win.
            builder.Configuration.Sources.Insert(0, new MemoryConfigurationSource
            {
                InitialData = builder.Services.Select(d => d.ImplementationInstance).OfType<TestHostSetting>().GroupBy(s => s.Name, (_, same) => same.Last()).ToDictionary(s => s.Name, s => s.Value),
            });
            ProblemDetailCheck.Install(builder.Services);

            var app = builder.Build();
            built = Stopwatch.GetTimestamp();
            TestRunTimings.HostBuilt();
            try
            {
                app.UseSnugshelf();
            }
            catch
            {
                await app.DisposeAsync();
                throw;
            }
            var host = new TestHost(app, logs) { _kind = kind };
            host.ExitCode = await StartupSequence.RunAsync(app.Services, cancellationToken);
            startupDone = Stopwatch.GetTimestamp();
            if (host.ExitCode == ExitCodes.Ok)
            {
                await app.StartAsync(cancellationToken);
                started = Stopwatch.GetTimestamp();
                host._started = true;
                if (loopback)
                    host.BaseAddress = new Uri(app.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.Single());
            }
            return host;
        }
        finally
        {
            TestRunTimings.HostStarted(startedUtc, kind, begin, built, startupDone, started);
        }
    }

    /// <summary>
    /// Replaces the registered <see cref="IJobLock"/> with a <see cref="WaitSignalingJobLock"/> around it; call from
    /// <c>configureServices</c>. The decorator reports every acquire that has to wait for a holder.
    /// </summary>
    public static WaitSignalingJobLock SignalLockWaits(IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        var registered = services.Last(d => d.ServiceType == typeof(IJobLock));
        services.Remove(registered);
        var decorator = new WaitSignalingJobLock();
        services.AddSingleton<IJobLock>(sp =>
        {
            decorator.Attach(registered switch
            {
                { ImplementationInstance: IJobLock instance } => instance,
                { ImplementationFactory: { } factory } => (IJobLock)factory(sp),
                _ => (IJobLock)ActivatorUtilities.CreateInstance(sp, registered.ImplementationType!),
            });
            return decorator;
        });
        return decorator;
    }

    /// <summary>Host mit eigenem, am Ende gelöschtem Ordner (für Tests ohne <see cref="TestDatabase"/>).</summary>
    public static async Task<TestHost> StartInTempAsync(IReadOnlyDictionary<string, string?> settings, CancellationToken cancellationToken)
    {
        var root = Path.Combine(Path.GetTempPath(), "snugshelf-it", Guid.NewGuid().ToString("N"));
        var host = await StartAsync(root, settings, cancellationToken);
        host._ownedRoot = root;
        return host;
    }

    public HttpClient CreateClient() =>
        BaseAddress is { } address ? new HttpClient(new SocketsHttpHandler { AllowAutoRedirect = false }) { BaseAddress = address } : _app.GetTestClient();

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

/// <summary>
/// A setting that <c>configureServices</c> brings along, registered as an instance; the last one of a name counts, and a
/// setting of that name given to <see cref="TestHost.StartAsync"/> wins.
/// </summary>
public sealed record TestHostSetting(string Name, string? Value);

/// <summary>
/// The host's lock with a signal for waits (<see cref="TestHost.SignalLockWaits"/>): an acquire whose key is held
/// elsewhere is recorded in <see cref="Waits"/> and completes <see cref="WaitingAsync"/> before it waits.
/// </summary>
public sealed class WaitSignalingJobLock : IJobLock
{
    private readonly System.Collections.Concurrent.ConcurrentDictionary<string, TaskCompletionSource> _waiting = new(StringComparer.Ordinal);
    private IJobLock? _inner;

    public System.Collections.Concurrent.ConcurrentQueue<string> Waits { get; } = new();

    private IJobLock Inner => _inner ?? throw new InvalidOperationException("The host has not resolved its lock yet.");

    internal void Attach(IJobLock inner) => _inner ??= inner;

    /// <summary>Completes once an acquire of <paramref name="key"/> waits, at once if one already did.</summary>
    public Task WaitingAsync(string key) => Signal(key).Task;

    public Task<IAsyncDisposable?> TryAcquireAsync(string key, CancellationToken cancellationToken) => Inner.TryAcquireAsync(key, cancellationToken);

    public async Task<IAsyncDisposable> AcquireAsync(string key, CancellationToken cancellationToken)
    {
        if (await Inner.TryAcquireAsync(key, cancellationToken) is { } free)
            return free;
        Waits.Enqueue(key);
        Signal(key).TrySetResult();
        return await Inner.AcquireAsync(key, cancellationToken);
    }

    private TaskCompletionSource Signal(string key) =>
        _waiting.GetOrAdd(key, _ => new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously));
}
