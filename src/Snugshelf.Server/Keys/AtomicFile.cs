namespace Snugshelf.Server.Keys;

/// <summary>
/// Schreibt Dateien so, dass sie nie halb geschrieben sind (ARCHITECTURE §9 „Schlüssel“): Inhalt in eine temporäre
/// Datei im selben Ordner, auf die Platte zwingen, dann per <c>rename</c> über das Ziel. Ein Abbruch vorher lässt
/// die alte Datei unberührt, Reste räumt <see cref="RemoveLeftovers"/> beim nächsten Laden weg.
/// </summary>
internal static class AtomicFile
{
    /// <summary>Endung der temporären Dateien. Eigene Endung, damit nie Dateien von Data Protection betroffen sind.</summary>
    internal const string TempSuffix = ".snugshelf-tmp";

    private const UnixFileMode OwnerOnly = UnixFileMode.UserRead | UnixFileMode.UserWrite;

    /// <param name="path">Ziel.</param>
    /// <param name="content">Neuer Inhalt.</param>
    /// <param name="beforeCommit">Nur für Tests: läuft nach dem Schreiben der temporären Datei und vor dem <c>rename</c>.</param>
    public static void Write(string path, ReadOnlySpan<byte> content, Action<string>? beforeCommit = null)
    {
        var directory = Path.GetDirectoryName(Path.GetFullPath(path))!;
        var temp = Path.Combine(directory, $".{Path.GetFileName(path)}.{Guid.NewGuid():N}{TempSuffix}");
        var options = new FileStreamOptions
        {
            Mode = FileMode.CreateNew,
            Access = FileAccess.Write,
            Share = FileShare.None,
            Options = FileOptions.WriteThrough,
        };
        if (!OperatingSystem.IsWindows())
            options.UnixCreateMode = OwnerOnly;
        try
        {
            using (var stream = new FileStream(temp, options))
            {
                stream.Write(content);
                stream.Flush(flushToDisk: true);
            }
            beforeCommit?.Invoke(temp);
            File.Move(temp, path, overwrite: true);
        }
        catch
        {
            TryDelete(temp);
            throw;
        }
    }

    /// <summary>Entfernt temporäre Dateien eines abgebrochenen Schreibvorgangs.</summary>
    public static int RemoveLeftovers(string directory)
    {
        var removed = 0;
        foreach (var file in Directory.EnumerateFiles(directory, "*" + TempSuffix))
        {
            if (TryDelete(file))
                removed++;
        }
        return removed;
    }

    private static bool TryDelete(string file)
    {
        try
        {
            File.Delete(file);
            return true;
        }
        catch (IOException)
        {
            return false;
        }
        catch (UnauthorizedAccessException)
        {
            return false;
        }
    }
}
