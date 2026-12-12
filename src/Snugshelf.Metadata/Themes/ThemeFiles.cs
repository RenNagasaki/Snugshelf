using System.Text.RegularExpressions;
using Microsoft.Extensions.Logging;
using Snugshelf.Core.Configuration;
using Snugshelf.Core.Themes;
using Snugshelf.Metadata.Http;

namespace Snugshelf.Metadata.Themes;

/// <summary>Eine gefundene lokale Titelmusik.</summary>
public sealed record LocalTheme(string Path, long Size);

/// <summary>
/// Titelmusik (D125): lokale Datei <c>theme.mp3</c>/<c>theme.m4a</c>/<c>theme.ogg</c> (Groß-/Kleinschreibung egal) im
/// Ordner des Films (dann im Sammelordner darüber, <see cref="MovieFolders"/>) bzw. im Serienordner, sonst bei <c>ThemeDownload</c> einmal von <see cref="DownloadBase"/> (TVDB-ID)
/// in <c>{Paths:Cache}/themes</c>. Nie in Medienordner schreiben.
/// </summary>
public sealed partial class ThemeFiles(SnugshelfSettings settings, SafeDownloader downloader, ILogger<ThemeFiles> logger)
{
    public static readonly Uri DownloadBase = new("https://tvthemes.plexapp.com/");

    public const long MaxDownloadBytes = 10 * 1024 * 1024;

    public string Root => Path.Combine(settings.Paths.Cache, "themes");

    /// <summary>Folders searched for a movie's theme, in order (<see cref="ThemeFileRule.MovieFolders"/>).</summary>
    public static IReadOnlyList<string> MovieFolders(string firstFile, IReadOnlyCollection<string> libraryFolders) =>
        ThemeFileRule.MovieFolders(firstFile, libraryFolders);

    /// <summary>The first hit of <see cref="FindLocal(string)"/> over <paramref name="folders"/> in their order.</summary>
    public static LocalTheme? FindLocal(IEnumerable<string> folders)
    {
        ArgumentNullException.ThrowIfNull(folders);
        foreach (var folder in folders)
        {
            if (FindLocal(folder) is { } found)
                return found;
        }
        return null;
    }

    /// <summary>Erste vorhandene Datei in der Reihenfolge mp3, m4a, ogg, sonst <c>null</c>.</summary>
    public static LocalTheme? FindLocal(string folder)
    {
        ArgumentNullException.ThrowIfNull(folder);
        try
        {
            var found = ThemeFileRule.Pick(Directory.EnumerateFiles(folder), f => Path.GetFileName(f));
            if (found is not null)
                return new LocalTheme(found, new FileInfo(found).Length);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return null;
        }
        return null;
    }

    /// <summary>Dateiname im Cache für eine TVDB-ID, <c>null</c> bei einer ungültigen ID.</summary>
    public static string? DownloadNameFor(string? tvdbId) => tvdbId is not null && TvdbId().IsMatch(tvdbId) ? tvdbId + ".mp3" : null;

    public bool DownloadExists(string name) => File.Exists(DownloadPath(name));

    /// <summary>Lädt die Titelmusik und legt sie ab. Größe der Datei, <c>null</c> = nicht zu haben (merkt sich der Aufrufer).</summary>
    public async Task<long?> DownloadAsync(string name, CancellationToken cancellationToken)
    {
        byte[] data;
        try
        {
            data = await downloader.DownloadAsync(new Uri(DownloadBase, name), MaxDownloadBytes, "audio/mpeg", cancellationToken).ConfigureAwait(false);
        }
        catch (DownloadRejectedException e)
        {
            LogMissed(logger, name, e.Reason);
            return null;
        }
        if (data.Length == 0)
            return null;
        var path = DownloadPath(name);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        await File.WriteAllBytesAsync(temporary, data, cancellationToken).ConfigureAwait(false);
        File.Move(temporary, path, overwrite: true);
        return data.Length;
    }

    /// <summary>Voller Pfad im Cache, nur unterhalb von <see cref="Root"/>.</summary>
    public string DownloadPath(string name)
    {
        var root = Path.GetFullPath(Root);
        var full = Path.GetFullPath(Path.Combine(root, name));
        if (!full.StartsWith(root + Path.DirectorySeparatorChar, StringComparison.Ordinal))
            throw new ArgumentException($"Theme path '{name}' leaves the cache.", nameof(name));
        return full;
    }

    public static string ContentTypeOf(string path) => Path.GetExtension(path).ToLowerInvariant() switch
    {
        ".m4a" => "audio/mp4",
        ".ogg" => "audio/ogg",
        _ => "audio/mpeg",
    };

    [GeneratedRegex("^[0-9]{1,12}$")]
    private static partial Regex TvdbId();

    [LoggerMessage(Level = LogLevel.Information, Message = "Theme {Name} not available: {Reason}")]
    private static partial void LogMissed(ILogger logger, string name, string reason);
}
