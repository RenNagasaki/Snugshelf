using System.Diagnostics;
using System.Runtime.InteropServices;

namespace Snugshelf.Streaming.Transcoding;

/// <summary>
/// POSIX-Signale an einen FFmpeg-Prozess: Drossel per <c>SIGSTOP</c>/<c>SIGCONT</c> (Spike M3: angehalten kostet er keine
/// CPU und schreibt nichts) und sanftes Beenden per <c>SIGTERM</c> (ARCHITECTURE §9). Nummern je Plattform, unter Windows
/// (kein Zielsystem) ohne Wirkung.
/// <para>
/// Die Drossel per Signal nur unter Linux (<see cref="CanThrottle"/>, das Image): Unter macOS meldet <c>waitid</c> der .NET-Runtime
/// auch angehaltene Kinder, ihr Signal-Thread dreht dann auf einem ganzen Kern und jedes <c>Process.Start</c> im Prozess wartet bis
/// zum <c>SIGCONT</c> (gemessen 2026-11-24 mit SDK 10: 2 s CPU in 2 s, <c>Process.Start</c> &gt; 5 s; unter Linux 0 ms und 3 ms).
/// Das ließ die <c>TranscodeTests</c> unter Last scheitern. macOS ist kein Betriebsziel, dort und auf anderen Systemen (FreeBSD nicht gemessen) bremst nur <c>-readrate</c>.
/// </para>
/// </summary>
public static class ProcessSignals
{
    public static bool Supported => OperatingSystem.IsLinux() || OperatingSystem.IsMacOS() || OperatingSystem.IsFreeBSD();

    /// <summary><c>SIGSTOP</c>/<c>SIGCONT</c> der Drossel wirken (nur Linux), sonst sind <see cref="Pause"/> und <see cref="Resume"/> ohne Wirkung.</summary>
    public static bool CanThrottle => OperatingSystem.IsLinux();

    private static int Stop => OperatingSystem.IsLinux() ? 19 : 17;

    private static int Continue => OperatingSystem.IsLinux() ? 18 : 19;

    private const int SigTerm = 15;

    public static bool Pause(Process process) => CanThrottle && Send(process, Stop);

    public static bool Resume(Process process) => CanThrottle && Send(process, Continue);

    /// <summary><c>SIGTERM</c>, danach <c>SIGCONT</c>, damit auch ein angehaltener Prozess es verarbeitet.</summary>
    public static bool Terminate(Process process)
    {
        var sent = Send(process, SigTerm);
        Send(process, Continue);
        return sent;
    }

    private static bool Send(Process process, int signal)
    {
        ArgumentNullException.ThrowIfNull(process);
        if (!Supported)
            return false;
        try
        {
            return !process.HasExited && NativeMethods.Kill(process.Id, signal) == 0;
        }
        catch (InvalidOperationException)
        {
            return false;
        }
    }

    private static class NativeMethods
    {
        [DllImport("libc", EntryPoint = "kill", SetLastError = true)]
        [DefaultDllImportSearchPaths(DllImportSearchPath.SafeDirectories)]
        internal static extern int Kill(int pid, int signal);
    }
}
