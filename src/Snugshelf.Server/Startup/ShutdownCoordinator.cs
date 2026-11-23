using Snugshelf.Data.Lifecycle;

namespace Snugshelf.Server.Startup;

/// <summary>
/// Gerüst des Graceful Shutdown (§9, <c>HostOptions.ShutdownTimeout</c> = 30 s): setzt die Readiness nach dem Start
/// auf grün und beim Beginn des Stoppens auf rot, danach laufen die <see cref="IShutdownStep"/>s nacheinander.
/// Ein Fehler in einem Schritt hält die übrigen nicht auf.
/// </summary>
public sealed partial class ShutdownCoordinator(
    IReadiness readiness,
    IEnumerable<IShutdownStep> steps,
    ILogger<ShutdownCoordinator> logger) : IHostedLifecycleService
{
    public static readonly TimeSpan ShutdownTimeout = TimeSpan.FromSeconds(30);

    public Task StartingAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    public Task StartAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    public Task StartedAsync(CancellationToken cancellationToken)
    {
        readiness.MarkReady();
        return Task.CompletedTask;
    }

    public async Task StoppingAsync(CancellationToken cancellationToken)
    {
        readiness.MarkNotReady();
        foreach (var step in steps.OrderBy(s => s.Order))
        {
            try
            {
                await step.RunAsync(cancellationToken).ConfigureAwait(false);
            }
#pragma warning disable CA1031 // Jeder Schritt soll laufen, auch wenn ein früherer scheitert.
            catch (Exception e)
#pragma warning restore CA1031
            {
                LogStepFailed(e, step.Name);
            }
        }
    }

    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    public Task StoppedAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    [LoggerMessage(Level = LogLevel.Error, Message = "Shutdown step {Step} failed")]
    private partial void LogStepFailed(Exception exception, string step);
}
