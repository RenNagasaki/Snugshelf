using System.Globalization;

namespace Snugshelf.Server.Startup;

/// <summary>
/// Effektive UID/GID des Prozesses für die <c>chown</c>-Meldung, gelesen aus <c>/proc/self/status</c> (Linux, also
/// das Image). Anderswo <c>null</c>, die Meldung nennt dann keine Zahlen.
/// </summary>
public static class UnixIdentity
{
    public static (uint Uid, uint Gid)? Current() => FromProcStatus("/proc/self/status");

    internal static (uint Uid, uint Gid)? FromProcStatus(string path)
    {
        try
        {
            if (!File.Exists(path))
                return null;
            uint? uid = null, gid = null;
            foreach (var line in File.ReadLines(path))
            {
                // "Uid:\t<real>\t<effective>\t<saved>\t<fs>"
                if (line.StartsWith("Uid:", StringComparison.Ordinal))
                    uid = Effective(line);
                else if (line.StartsWith("Gid:", StringComparison.Ordinal))
                    gid = Effective(line);
            }
            return uid is { } u && gid is { } g ? (u, g) : null;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    private static uint? Effective(string line)
    {
        var fields = line.Split(['\t', ' '], StringSplitOptions.RemoveEmptyEntries);
        return fields.Length > 2 && uint.TryParse(fields[2], NumberStyles.None, CultureInfo.InvariantCulture, out var id) ? id : null;
    }
}
