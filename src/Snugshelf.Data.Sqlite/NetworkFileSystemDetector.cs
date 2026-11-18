namespace Snugshelf.Data.Sqlite;

/// <summary>
/// Startwarnung (DATABASE.md): Liegt die SQLite-Datei auf einem Netz- oder FUSE-Dateisystem? Erkannt über den
/// längsten passenden Mount-Punkt in <c>/proc/mounts</c> (nfs, cifs/smb, fuse, virtiofs). Ohne Datei (macOS) nie.
/// </summary>
public static class NetworkFileSystemDetector
{
    public const string ProcMounts = "/proc/mounts";

    private static readonly string[] NetworkTypes = ["nfs", "nfs4", "cifs", "smb3", "smbfs", "virtiofs", "9p"];

    /// <summary>Dateisystem-Typ, wenn er als Netz/FUSE gilt, sonst <c>null</c>.</summary>
    public static string? Detect(string databasePath, string mountsFile = ProcMounts)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(databasePath);
        if (!File.Exists(mountsFile))
            return null;

        var full = Path.GetFullPath(databasePath);
        string? bestType = null;
        var bestLength = -1;
        foreach (var line in File.ReadLines(mountsFile))
        {
            var parts = line.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length < 3)
                continue;
            var mountPoint = Unescape(parts[1]);
            if (mountPoint.Length > bestLength && IsBelow(full, mountPoint))
            {
                bestLength = mountPoint.Length;
                bestType = parts[2];
            }
        }

        return bestType is not null && IsNetworkType(bestType) ? bestType : null;
    }

    public static bool IsNetworkType(string type) =>
        NetworkTypes.Contains(type, StringComparer.Ordinal) || type.StartsWith("fuse", StringComparison.Ordinal);

    private static bool IsBelow(string path, string mountPoint) =>
        mountPoint == "/" || path == mountPoint || path.StartsWith(mountPoint.TrimEnd('/') + "/", StringComparison.Ordinal);

    /// <summary><c>/proc/mounts</c> schreibt Leerzeichen, Tab und Backslash oktal (<c>\040</c>, <c>\011</c>, <c>\134</c>).</summary>
    private static string Unescape(string value) =>
        value.Replace("\\040", " ", StringComparison.Ordinal).Replace("\\011", "\t", StringComparison.Ordinal).Replace("\\134", "\\", StringComparison.Ordinal);
}
