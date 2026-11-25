namespace Snugshelf.Cleanup.Rules;

/// <summary>
/// Freier Platz des Volumes eines Bibliotheksordners (Auslöser <c>diskFreePercent</c>, DELETION_RULES §Bedingungen). Eine
/// Schnittstelle, damit Tests den Platz fälschen; im Nachzug mit den Ordner-Prüfungen aus <c>m4-actions</c> (read-only) und
/// <c>m4-candidates</c> (fehlt, leer) zu einem <c>ILibraryVolumes</c> zusammenführen (Review N-1).
/// </summary>
public interface ILibraryVolumeSpace
{
    /// <summary>Freier Anteil in Prozent (0 bis 100) für den Nutzer des Prozesses, <c>null</c> = nicht messbar (Ordner fehlt).</summary>
    double? FreePercent(string folderPath);
}

/// <summary>Über <see cref="DriveInfo"/>: unter Linux <c>statvfs</c> auf den Ordner selbst, also das Volume, auf dem er liegt.</summary>
public sealed class LibraryVolumeSpace : ILibraryVolumeSpace
{
    public double? FreePercent(string folderPath)
    {
        ArgumentNullException.ThrowIfNull(folderPath);
        try
        {
            if (!Directory.Exists(folderPath))
                return null;
            var drive = new DriveInfo(folderPath);
            return drive.TotalSize <= 0 ? null : 100d * drive.AvailableFreeSpace / drive.TotalSize;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException)
        {
            return null;
        }
    }
}
