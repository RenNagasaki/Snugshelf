using System.Diagnostics;
using Snugshelf.Streaming.Transcoding;

namespace Snugshelf.Streaming.Tests.Transcoding;

/// <summary>
/// Drossel per <c>SIGSTOP</c>/<c>SIGCONT</c> nur unter Linux: Unter macOS lässt ein angehaltenes Kind den Signal-Thread der
/// .NET-Runtime drehen und blockiert <c>Process.Start</c> (ProcessSignals, 2026-11-24).
/// </summary>
public sealed class ProcessSignalsTests
{
    [Fact]
    public void Throttle_signals_only_on_linux()
    {
        Assert.Equal(OperatingSystem.IsLinux(), ProcessSignals.CanThrottle);
    }

    [Fact]
    public async Task Pause_stops_the_process_on_linux_and_does_nothing_elsewhere()
    {
        if (!ProcessSignals.Supported)
            return;
        using var child = Process.Start(new ProcessStartInfo("sleep", "30") { UseShellExecute = false })!;
        try
        {
            Assert.Equal(ProcessSignals.CanThrottle, ProcessSignals.Pause(child));
            if (!ProcessSignals.CanThrottle)
            {
                // Kein angehaltenes Kind: Ein weiterer Prozess startet sofort (unter macOS sonst erst nach dem SIGCONT).
                var started = Stopwatch.StartNew();
                using var other = Process.Start(new ProcessStartInfo("true") { UseShellExecute = false })!;
                await other.WaitForExitAsync(TestContext.Current.CancellationToken);
                Assert.True(started.Elapsed < TimeSpan.FromSeconds(2), $"Process.Start took {started.ElapsedMilliseconds} ms");
            }
            Assert.Equal(ProcessSignals.CanThrottle, ProcessSignals.Resume(child));
        }
        finally
        {
            child.Kill();
        }
    }
}
