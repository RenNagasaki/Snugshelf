using Snugshelf.Addons.Abstractions.Jobs;
using Snugshelf.Data.Lifecycle;
using Snugshelf.Server.Addons.Registries;
using Snugshelf.Server.Startup;

namespace Snugshelf.Server.Addons.Hosting;

/// <summary>
/// Runs every addon timer in its own loop on the injected <see cref="TimeProvider"/> once the start is complete (step 15):
/// first run one interval after the start or after the delay the timer was registered with, then every interval. After a clock jump past several intervals it runs once
/// and continues one interval later, it never catches up.
/// </summary>
public sealed class AddonTimers(AddonRegistry registry, StartupCompletion startup, AddonFailureGuard guard, TimeProvider time) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        try
        {
            await startup.Completed.WaitAsync(stoppingToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            return;
        }
        var loops = registry.Addons.SelectMany(a => a.Contributions.Timers.Select(t => RunAsync(a, t, stoppingToken))).ToList();
        await Task.WhenAll(loops).ConfigureAwait(false);
    }

    private async Task RunAsync(LoadedAddon addon, AddonTimerRegistration timer, CancellationToken stoppingToken)
    {
        var next = time.GetUtcNow() + timer.FirstRunAfter;
        try
        {
            while (!stoppingToken.IsCancellationRequested)
            {
                var delay = next - time.GetUtcNow();
                if (delay > TimeSpan.Zero)
                    await Task.Delay(delay, time, stoppingToken).ConfigureAwait(false);
                else
                    await Task.Yield(); // Without it a handler due at once would hold up the start of the other loops.
                await guard.RunAsync(addon.Id, $"timer {timer.Name}", async () =>
                {
                    await using var scope = addon.Services.CreateAsyncScope();
                    var handler = (IAddonTimer)scope.ServiceProvider.GetRequiredService(timer.HandlerType);
                    await handler.RunAsync(stoppingToken).ConfigureAwait(false);
                }, stoppingToken).ConfigureAwait(false);
                next = NextRun(next, time.GetUtcNow(), timer.Interval);
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            // Stopping.
        }
    }

    /// <summary>The run after <paramref name="due"/>: one interval later, or one interval after now when that is already past.</summary>
    public static DateTimeOffset NextRun(DateTimeOffset due, DateTimeOffset now, TimeSpan interval)
    {
        var next = due + interval;
        return next <= now ? now + interval : next;
    }
}

/// <summary>
/// Shutdown of the addons after the jobs were cancelled: timers and event deliveries stop, then every addon's service
/// provider is disposed and its load context unloaded.
/// </summary>
public sealed class AddonShutdownStep(AddonTimers timers, AddonEventDispatcher events, AddonRegistry registry) : IShutdownStep
{
    public int Order => ShutdownOrder.Jobs + 10;

    public string Name => "addons";

    public async Task RunAsync(CancellationToken cancellationToken)
    {
        await timers.StopAsync(cancellationToken).ConfigureAwait(false);
        await events.StopAsync().ConfigureAwait(false);
        await registry.DisposeAddonsAsync().ConfigureAwait(false);
    }
}
