namespace Snugshelf.Server.Startup;

/// <summary>
/// Startschritt 3 (ARCHITECTURE §9): verwaiste Transcode-Ordner löschen. Nach einem Neustart läuft kein FFmpeg mehr,
/// Transcode-Sessions starten es beim nächsten Abruf neu. Gelöscht werden nur Unterordner, deren Name eine Session-ID
/// (GUID) ist (<c>/transcode/{sessionId}/</c>, PLAYBACK). Ein falsch gesetztes <c>Paths:Transcode</c> löscht so nichts Fremdes.
/// </summary>
public static class TranscodeCleanup
{
    public static int Run(string transcodePath, ILogger logger)
    {
        ArgumentNullException.ThrowIfNull(logger);
        if (!Directory.Exists(transcodePath))
            return 0;

        var removed = 0;
        foreach (var directory in Directory.EnumerateDirectories(transcodePath))
        {
            if (!Guid.TryParse(Path.GetFileName(directory), out _))
                continue;
            try
            {
                Directory.Delete(directory, recursive: true);
                removed++;
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                logger.LogWarning(e, "Could not remove orphaned transcode folder {Folder}", directory);
            }
        }

        if (removed > 0)
            logger.LogInformation("Removed {Count} orphaned transcode folder(s) from {Path}", removed, transcodePath);
        return removed;
    }
}
