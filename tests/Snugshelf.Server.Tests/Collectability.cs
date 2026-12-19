using System.Diagnostics;

namespace Snugshelf.Server.Tests;

/// <summary>Whether a disposed host or app is garbage (linked into the integration tests, tests/CLAUDE.md "Host lifetime").</summary>
public static class Collectability
{
    private static readonly TimeSpan Limit = TimeSpan.FromSeconds(5);

    /// <summary>
    /// True once a forced GC collects the target. Retries for up to 5 s: work that finishes a few ms after
    /// <c>DisposeAsync</c> may still hold a host briefly, while a real root (timer, static) holds it for good.
    /// </summary>
    public static async Task<bool> IsCollectedAsync(WeakReference reference, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(reference);
        var watch = Stopwatch.StartNew();
        while (true)
        {
            // The continuation after DisposeAsync runs nested in its frames, which still reference the app; yielding
            // unwinds them, so only real roots (timers, statics) are left.
            await Task.Yield();
            for (var round = 0; round < 3; round++)
            {
                GC.Collect();
                GC.WaitForPendingFinalizers();
            }
            GC.Collect();
            if (!reference.IsAlive)
                return true;
            if (watch.Elapsed >= Limit)
                return false;
            await Task.Delay(50, cancellationToken);
        }
    }
}
