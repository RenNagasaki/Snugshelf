namespace Snugshelf.Cleanup;

/// <summary>
/// Zustand der Bibliotheksordner für die Lösch-Regeln (Review N-1): da, nicht leer (Mount-Check des Laufs), beschreibbar
/// (Scharfschalten von <c>DeleteFiles</c>/<c>MoveToTrash</c>) und freier Platz (<c>diskFreePercent</c>). Die eine Stelle, die
/// Ordner prüft; Dateien löscht und verschiebt nur <c>ILibraryFileSystem</c>. Tests ersetzen es per DI.
/// </summary>
public interface ILibraryVolumes
{
    /// <summary>Gibt es den Ordner (Bibliotheksordner gemountet)?</summary>
    bool Exists(string folder);

    /// <summary>Liegt im Ordner etwas? Fehlt er oder ist er nicht lesbar, <c>false</c> (ein ausgehängter Mount ist meist leer).</summary>
    bool HasEntries(string folder);

    /// <summary>Lässt sich im Ordner nichts anlegen (read-only Mount oder ohne Schreibrecht)? Schreibtest mit einer Probedatei.</summary>
    bool IsReadOnly(string folder);

    /// <summary>Freier Anteil in Prozent (0 bis 100) für den Nutzer des Prozesses, <c>null</c> = nicht messbar (Ordner fehlt).</summary>
    double? FreePercent(string folder);
}

/// <summary>Echte Umsetzung über das Dateisystem des Prozesses.</summary>
public sealed class LibraryVolumes : ILibraryVolumes
{
    /// <summary>Präfix der Probedatei von <see cref="IsReadOnly"/>.</summary>
    public const string ProbePrefix = ".snugshelf-write-probe-";

    public bool Exists(string folder) => Directory.Exists(folder);

    public bool HasEntries(string folder)
    {
        try
        {
            return Directory.Exists(folder) && Directory.EnumerateFileSystemEntries(folder).Any();
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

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

    /// <summary>Über <see cref="DriveInfo"/>: unter Linux <c>statvfs</c> auf den Ordner selbst, also das Volume, auf dem er liegt.</summary>
    public double? FreePercent(string folder)
    {
        ArgumentNullException.ThrowIfNull(folder);
        try
        {
            if (!Directory.Exists(folder))
                return null;
            var drive = new DriveInfo(folder);
            return drive.TotalSize <= 0 ? null : 100d * drive.AvailableFreeSpace / drive.TotalSize;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException)
        {
            return null;
        }
    }
}
