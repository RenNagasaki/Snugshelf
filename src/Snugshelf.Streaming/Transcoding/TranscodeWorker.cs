using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Snugshelf.Core.Entities;
using Microsoft.Extensions.Logging;
using Snugshelf.Core.Events;
using Snugshelf.Core.Playback;
using Snugshelf.Data.Lifecycle;

namespace Snugshelf.Streaming.Transcoding;

/// <summary>
/// Hintergrunddienst des <see cref="TranscodeManager"/> (M-3): abonniert <see cref="PlaybackSessionChanged"/> (der Handler
/// reiht nur ein), beendet Prozesse und löscht Ordner aus <see cref="TranscodeManager.Commands"/> und ruft einmal je Sekunde
/// <see cref="TranscodeManager.SweepAsync"/> (Leerlauf, Fenster). Ausnahmen bleiben hier.
/// </summary>
public sealed partial class TranscodeWorker(IServiceProvider services, IEventBus events, ILogger<TranscodeWorker> logger) : BackgroundService
{
    private static readonly TimeSpan SweepInterval = TimeSpan.FromSeconds(1);

    private TranscodeManager manager = null!;

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        // Erst hier auflösen: Der OpenAPI-Export beim Build startet den Host ohne gültige Einstellungen.
        try
        {
            manager = services.GetRequiredService<TranscodeManager>();
        }
#pragma warning disable CA1031 // Ohne Einstellungen (OpenAPI-Export) bleibt der Dienst untätig, der echte Start bricht vorher ab.
        catch (Exception e)
#pragma warning restore CA1031
        {
            LogInactive(logger, e.GetType().Name);
            return;
        }
        using var subscription = events.Subscribe<PlaybackSessionChanged>(manager.OnSessionChanged);
        var commands = HandleCommandsAsync(stoppingToken);
        using var timer = new PeriodicTimer(SweepInterval);
        try
        {
            while (await timer.WaitForNextTickAsync(stoppingToken).ConfigureAwait(false))
            {
                try
                {
                    await manager.SweepAsync(stoppingToken).ConfigureAwait(false);
                }
#pragma warning disable CA1031 // Ein Fehler im Durchlauf hält den Dienst nicht an.
                catch (Exception e) when (e is not OperationCanceledException)
#pragma warning restore CA1031
                {
                    LogFailed(logger, e);
                }
            }
        }
        catch (OperationCanceledException)
        {
            // Shutdown.
        }
        await commands.ConfigureAwait(false);
    }

    private async Task HandleCommandsAsync(CancellationToken stoppingToken)
    {
        try
        {
            await foreach (var command in manager.Commands.ReadAllAsync(stoppingToken).ConfigureAwait(false))
            {
                try
                {
                    await manager.HandleAsync(command, stoppingToken).ConfigureAwait(false);
                }
#pragma warning disable CA1031 // Ein Auftrag darf die übrigen nicht aufhalten.
                catch (Exception e) when (e is not OperationCanceledException)
#pragma warning restore CA1031
                {
                    LogFailed(logger, e);
                }
            }
        }
        catch (OperationCanceledException)
        {
            // Shutdown.
        }
    }

    [LoggerMessage(Level = LogLevel.Debug, Message = "Transcode worker inactive: {Reason}")]
    private static partial void LogInactive(ILogger logger, string reason);

    [LoggerMessage(Level = LogLevel.Error, Message = "Transcode worker step failed")]
    private static partial void LogFailed(ILogger logger, Exception exception);
}

/// <summary>
/// Shutdown-Schritt 3 (ARCHITECTURE §9, <see cref="ShutdownOrder.Transcode"/>): FFmpeg beenden, <c>/transcode</c> leeren.
/// Der Manager wird erst beim Lauf aufgelöst (der Koordinator entsteht auch im OpenAPI-Export ohne Einstellungen).
/// </summary>
public sealed class TranscodeShutdownStep(IServiceProvider services) : IShutdownStep
{
    public int Order => ShutdownOrder.Transcode;

    public string Name => "transcode";

    public Task RunAsync(CancellationToken cancellationToken) => services.GetRequiredService<TranscodeManager>().StopAllAsync(cancellationToken);
}

/// <summary>HLS-URL für Remux und Transcode (<see cref="MediaPaths.Stream"/>, <c>master.m3u8</c>) with <see cref="StreamRevision.Of"/>.</summary>
public sealed class HlsUrlFactory : IStreamUrlFactory
{
    public IReadOnlySet<PlaybackMode> Modes { get; } = new HashSet<PlaybackMode> { PlaybackMode.Remux, PlaybackMode.Transcode };

    public string CreateUrl(StreamUrlRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        return MediaPaths.Stream(request.SessionId, request.Token, StreamRevision.Of(request.Decision), "master.m3u8");
    }
}
