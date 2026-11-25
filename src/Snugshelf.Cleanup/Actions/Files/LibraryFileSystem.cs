using System.Runtime.InteropServices;

namespace Snugshelf.Cleanup.Actions.Files;

/// <summary>Ausgang einer Dateioperation von <see cref="ILibraryFileSystem"/>, ohne Ausnahme für die erwarteten Fälle.</summary>
public enum LibraryFileResult
{
    Ok,

    /// <summary>Quelle fehlt (ENOENT).</summary>
    NotFound,

    /// <summary>Ziel ist belegt (EEXIST), nichts überschrieben.</summary>
    Exists,

    /// <summary>Quelle und Ziel liegen auf verschiedenen Dateisystemen (EXDEV), nichts kopiert.</summary>
    CrossDevice,

    /// <summary>Keine Rechte (EACCES, EPERM, Review N-6).</summary>
    AccessDenied,

    /// <summary>Jeder andere Fehler, Text in <see cref="LibraryFileOutcome.Message"/>.</summary>
    Failed,
}

/// <summary>Ergebnis samt Fehlertext für Audit und Log.</summary>
public readonly record struct LibraryFileOutcome(LibraryFileResult Result, string? Message = null)
{
    public static LibraryFileOutcome Success { get; } = new(LibraryFileResult.Ok);

    public bool Ok => Result == LibraryFileResult.Ok;
}

/// <summary>
/// Dateisystem der Bibliotheksordner für die Lösch-Aktionen (M4 <c>m4-actions</c>, Review H-7, N-1). Die einzige Stelle, die
/// in <c>Snugshelf.Cleanup</c> Dateien verschiebt oder löscht, damit Tests EXDEV, EACCES und read-only nachstellen können.
/// Verschoben wird nie über <c>File.Move</c>/<c>Directory.Move</c> (kopiert bei EXDEV und überschreibt), sondern nur über
/// <see cref="RenameNoReplace"/>. Für den Nachzug so geschnitten, dass es mit dem Mount-Check des Laufs und dem freien
/// Platz aus <c>m4-rules</c> zu einem <c>ILibraryVolumes</c> zusammengehen kann (<see cref="FolderExists"/>, <see cref="IsReadOnly"/>).
/// </summary>
public interface ILibraryFileSystem
{
    /// <summary>Gibt es den Ordner (Bibliotheksordner gemountet)?</summary>
    bool FolderExists(string path);

    /// <summary>Lässt sich im Ordner nichts anlegen (read-only Mount oder ohne Schreibrecht)? Schreibtest mit einer Probedatei.</summary>
    bool IsReadOnly(string folder);

    /// <summary>Liegt dort etwas (Datei, Ordner oder Symlink, auch ein toter)? Wie <c>lstat</c>.</summary>
    bool Exists(string path);

    /// <summary>Löscht eine Datei. Fehlt sie schon, <see cref="LibraryFileResult.NotFound"/>.</summary>
    LibraryFileOutcome DeleteFile(string path);

    /// <summary>Legt einen Ordner samt Eltern an.</summary>
    LibraryFileOutcome CreateDirectory(string path);

    /// <summary>Löscht einen leeren Ordner; nicht leer oder fehlend → kein Erfolg, nie rekursiv.</summary>
    bool DeleteEmptyDirectory(string path);

    /// <summary>
    /// <c>rename(2)</c> ohne Überschreiben: Linux <c>renameat2(RENAME_NOREPLACE)</c>, macOS <c>renamex_np(RENAME_EXCL)</c>.
    /// Kennt das Dateisystem das Flag nicht (EINVAL, ENOSYS, ENOTSUP, fehlender Einsprungpunkt), prüft es das Ziel wie
    /// <c>lstat</c> und ruft dann <c>rename</c>. Nie kopieren.
    /// </summary>
    LibraryFileOutcome RenameNoReplace(string source, string target);
}

/// <summary>Echte Umsetzung über libc (Linux und macOS, das Image ist Linux).</summary>
public sealed partial class LibraryFileSystem : ILibraryFileSystem
{
    public const string ProbePrefix = ".snugshelf-write-probe-";

    // glibc liefert libc.so.6 (libc.so ist dort oft nur ein Linker-Skript), sonst die übliche Suche (musl, macOS).
    static LibraryFileSystem() => NativeLibrary.SetDllImportResolver(typeof(LibraryFileSystem).Assembly, (name, assembly, path) =>
        name == Native.Libc && OperatingSystem.IsLinux() && NativeLibrary.TryLoad("libc.so.6", assembly, path, out var handle) ? handle : IntPtr.Zero);

    public bool FolderExists(string path) => Directory.Exists(path);

    public bool IsReadOnly(string folder)
    {
        var probe = Path.Combine(folder, ProbePrefix + Guid.NewGuid().ToString("N"));
        try
        {
            using (File.Create(probe, 1, FileOptions.None))
            {
            }
            File.Delete(probe);
            return false;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return true;
        }
    }

    public bool Exists(string path) => File.Exists(path) || Directory.Exists(path) || new FileInfo(path).LinkTarget is not null;

    public LibraryFileOutcome DeleteFile(string path)
    {
        if (!Exists(path))
            return new LibraryFileOutcome(LibraryFileResult.NotFound);
        try
        {
            File.Delete(path);
            return LibraryFileOutcome.Success;
        }
        catch (UnauthorizedAccessException e)
        {
            return new LibraryFileOutcome(LibraryFileResult.AccessDenied, e.Message);
        }
        catch (IOException e)
        {
            return new LibraryFileOutcome(LibraryFileResult.Failed, e.Message);
        }
    }

    public LibraryFileOutcome CreateDirectory(string path)
    {
        try
        {
            Directory.CreateDirectory(path);
            return LibraryFileOutcome.Success;
        }
        catch (UnauthorizedAccessException e)
        {
            return new LibraryFileOutcome(LibraryFileResult.AccessDenied, e.Message);
        }
        catch (IOException e)
        {
            return new LibraryFileOutcome(LibraryFileResult.Failed, e.Message);
        }
    }

    public bool DeleteEmptyDirectory(string path)
    {
        try
        {
            if (!Directory.Exists(path) || new DirectoryInfo(path).LinkTarget is not null || Directory.EnumerateFileSystemEntries(path).Any())
                return false;
            Directory.Delete(path, recursive: false);
            return true;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    public LibraryFileOutcome RenameNoReplace(string source, string target)
    {
        ArgumentException.ThrowIfNullOrEmpty(source);
        ArgumentException.ThrowIfNullOrEmpty(target);
        int? errno = null;
        try
        {
            if (OperatingSystem.IsLinux())
                errno = Native.renameat2(Native.AtFdCwd, source, Native.AtFdCwd, target, Native.RenameNoReplace) == 0 ? 0 : Marshal.GetLastPInvokeError();
            else if (OperatingSystem.IsMacOS())
                errno = Native.renamex_np(source, target, Native.RenameExcl) == 0 ? 0 : Marshal.GetLastPInvokeError();
        }
        catch (DllNotFoundException e)
        {
            return new LibraryFileOutcome(LibraryFileResult.Failed, e.Message);
        }
        catch (EntryPointNotFoundException)
        {
            // Alte libc ohne renameat2 (z. B. glibc < 2.28): wie ENOSYS.
            errno = null;
        }
        if (errno is 0)
            return LibraryFileOutcome.Success;
        if (errno is { } code && !Errno.IsUnsupported(code))
            return Map(code, source, target);

        // Rückfall: Ziel prüfen, dann rename. Zwischen Prüfung und rename bleibt ein Fenster, das nur ein fremder Prozess
        // im Papierkorb- bzw. Bibliotheksordner treffen kann.
        if (Exists(target))
            return new LibraryFileOutcome(LibraryFileResult.Exists, $"{target} exists.");
        try
        {
            return Native.rename(source, target) == 0 ? LibraryFileOutcome.Success : Map(Marshal.GetLastPInvokeError(), source, target);
        }
        catch (DllNotFoundException e)
        {
            return new LibraryFileOutcome(LibraryFileResult.Failed, e.Message);
        }
    }

    private static LibraryFileOutcome Map(int errno, string source, string target) => errno switch
    {
        Errno.ENOENT => new LibraryFileOutcome(LibraryFileResult.NotFound, $"{source} does not exist."),
        Errno.EEXIST or Errno.ENOTEMPTY or Errno.ENOTEMPTYMac => new LibraryFileOutcome(LibraryFileResult.Exists, $"{target} exists."),
        Errno.EXDEV => new LibraryFileOutcome(LibraryFileResult.CrossDevice, $"{source} and {target} are on different file systems."),
        Errno.EACCES or Errno.EPERM or Errno.EROFS => new LibraryFileOutcome(LibraryFileResult.AccessDenied, $"Permission denied (errno {errno})."),
        _ => new LibraryFileOutcome(LibraryFileResult.Failed, $"rename failed with errno {errno}."),
    };

    /// <summary>errno-Werte, die Linux und macOS teilen, dazu die abweichenden je Plattform.</summary>
    private static class Errno
    {
        public const int EPERM = 1;
        public const int ENOENT = 2;
        public const int EACCES = 13;
        public const int EEXIST = 17;
        public const int EXDEV = 18;
        public const int EINVAL = 22;
        public const int EROFS = 30;
        public const int ENOSYS = 38;
        public const int ENOTEMPTY = 39;
        public const int ENOTSUPMac = 45;
        public const int ENOTEMPTYMac = 66;
        public const int ENOSYSMac = 78;
        public const int EOPNOTSUPP = 95;

        public static bool IsUnsupported(int errno) => OperatingSystem.IsMacOS()
            ? errno is EINVAL or ENOSYSMac or ENOTSUPMac
            : errno is EINVAL or ENOSYS or EOPNOTSUPP;
    }

    private static partial class Native
    {
        public const string Libc = "libc";
        public const int AtFdCwd = -100;
        public const uint RenameNoReplace = 1;
        public const uint RenameExcl = 0x4;

        [LibraryImport(Libc, SetLastError = true, StringMarshalling = StringMarshalling.Utf8)]
        public static partial int renameat2(int olddirfd, string oldpath, int newdirfd, string newpath, uint flags);

        [LibraryImport(Libc, SetLastError = true, StringMarshalling = StringMarshalling.Utf8)]
        public static partial int renamex_np(string from, string to, uint flags);

        [LibraryImport(Libc, SetLastError = true, StringMarshalling = StringMarshalling.Utf8)]
        public static partial int rename(string oldpath, string newpath);
    }
}
