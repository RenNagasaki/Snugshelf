using Snugshelf.Core.Data;

namespace Snugshelf.Server.Startup;

/// <summary>Exit-Code des Prozesses nach dem Ende des Hosts (<c>Program</c> gibt ihn zurück), 0 bis jemand ihn setzt.</summary>
public sealed class ProcessExitCode
{
    private volatile int _code;

    public int Code => _code;

    public void Set(int code) => _code = code;
}

/// <summary>Merkt sich, ob Startschritt 5 den Start-Lock geholt hat. Ohne ihn (z. B. Host in Tests) prüft niemand.</summary>
public sealed class InstanceLockHolder
{
    private volatile IInstanceLock? _held;

    public IInstanceLock? Held => _held;

    public void Set(IInstanceLock instanceLock) => _held = instanceLock;
}

/// <summary>
/// Prüft den Start-Lock alle 30 s (D26, DATABASE.md). Verloren und nicht neu zu holen: Readiness rot, Exit-Code
/// <see cref="ExitCodes.InstanceLocked"/>, Shutdown. Sonst könnte nach einem Postgres-Neustart eine zweite Instanz starten.
/// </summary>
public sealed partial class InstanceLockMonitor(
    InstanceLockHolder holder,
    IReadiness readiness,
    IHostApplicationLifetime lifetime,
    ProcessExitCode exitCode,
    ILogger<InstanceLockMonitor> logger) : BackgroundService
{
    public static readonly TimeSpan Interval = TimeSpan.FromSeconds(30);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(Interval);
        while (await timer.WaitForNextTickAsync(stoppingToken).ConfigureAwait(false))
        {
            if (await CheckOnceAsync(stoppingToken).ConfigureAwait(false) == InstanceLockState.Lost)
                return;
        }
    }

    /// <summary>Eine Prüfung, öffentlich für Tests.</summary>
    public async Task<InstanceLockState?> CheckOnceAsync(CancellationToken cancellationToken)
    {
        if (holder.Held is not { } instanceLock)
            return null;

        InstanceLockState state;
        try
        {
            state = await instanceLock.CheckAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            return null;
        }
#pragma warning disable CA1031 // Jeder Fehler der Prüfung zählt als Verlust.
        catch (Exception e)
#pragma warning restore CA1031
        {
            LogCheckFailed(e);
            state = InstanceLockState.Lost;
        }

        switch (state)
        {
            case InstanceLockState.Reacquired:
                LogReacquired();
                break;
            case InstanceLockState.Lost:
                LogLost();
                readiness.MarkNotReady();
                exitCode.Set(ExitCodes.InstanceLocked);
                lifetime.StopApplication();
                break;
        }
        return state;
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "Database connection of the start lock was lost and the lock is held again")]
    private partial void LogReacquired();

    [LoggerMessage(Level = LogLevel.Critical, Message = "Start lock lost and could not be taken again (another instance may run on this database, D26). Shutting down")]
    private partial void LogLost();

    [LoggerMessage(Level = LogLevel.Error, Message = "Start lock check failed")]
    private partial void LogCheckFailed(Exception exception);
}
