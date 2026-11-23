using System.Diagnostics;
using System.Runtime.InteropServices;

namespace Snugshelf.Streaming.Transcoding;

/// <summary>
/// POSIX-Signale an einen FFmpeg-Prozess: Drossel per <c>SIGSTOP</c>/<c>SIGCONT</c> (Spike M3: angehalten kostet er keine
/// CPU und schreibt nichts) und sanftes Beenden per <c>SIGTERM</c> (ARCHITECTURE §9). Nummern je Plattform, unter Windows
/// (kein Zielsystem) ohne Wirkung.
/// </summary>
public static class ProcessSignals
{
    public static bool Supported => OperatingSystem.IsLinux() || OperatingSystem.IsMacOS() || OperatingSystem.IsFreeBSD();

    private static int Stop => OperatingSystem.IsLinux() ? 19 : 17;

    private static int Continue => OperatingSystem.IsLinux() ? 18 : 19;

    private const int SigTerm = 15;

    public static bool Pause(Process process) => Send(process, Stop);

    public static bool Resume(Process process) => Send(process, Continue);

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
