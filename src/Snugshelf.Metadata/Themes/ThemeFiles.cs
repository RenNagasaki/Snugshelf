using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.Extensions.Logging;
using Snugshelf.Core.Configuration;
using Snugshelf.Core.Themes;
using Snugshelf.Metadata.Http;

namespace Snugshelf.Metadata.Themes;

/// <summary>A local theme file of one language (<c>null</c> = unknown).</summary>
public sealed record LocalTheme(string? Language, string Path, long Size);

/// <summary>
/// Theme music files (D125, D162): local files per language by <see cref="ThemeFileRule"/> in the movie folder (then the
/// collection folder, <see cref="MovieFolders"/>) or the show folder; downloads of the theme sources in
/// <c>{Paths:Cache}/themes</c> (<c>{tvdbId}.mp3</c> for tvthemes, <c>&lt;sha256(source+url)[..16]&gt;.&lt;ext&gt;</c> for
/// the others). Never writes into media folders.
/// </summary>
public sealed partial class ThemeFiles(SnugshelfSettings settings, SafeDownloader downloader, ILogger<ThemeFiles> logger)
{
    public const long MaxDownloadBytes = 10 * 1024 * 1024;

    /// <summary>Media types a theme source may offer, with the file extension of the download.</summary>
    public static IReadOnlyDictionary<string, string> MediaTypes { get; } = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
    {
        ["audio/mpeg"] = ".mp3",
        ["audio/mp4"] = ".m4a",
        ["audio/ogg"] = ".ogg",
    };

    public string Root => Path.Combine(settings.Paths.Cache, "themes");

    /// <summary>Folders searched for a movie's theme, in order (<see cref="ThemeFileRule.MovieFolders"/>).</summary>
    public static IReadOnlyList<string> MovieFolders(string firstFile, IReadOnlyCollection<string> libraryFolders) =>
        ThemeFileRule.MovieFolders(firstFile, libraryFolders);

    /// <summary>The theme files of the first of <paramref name="folders"/> that has any, one per language.</summary>
    public static IReadOnlyList<LocalTheme> FindLocal(IEnumerable<string> folders)
    {
        ArgumentNullException.ThrowIfNull(folders);
        foreach (var folder in folders)
        {
            if (FindLocal(folder) is { Count: > 0 } found)
                return found;
        }
        return [];
    }

    /// <summary>One theme file per language in <paramref name="folder"/>; empty for none or an unreadable folder.</summary>
    public static IReadOnlyList<LocalTheme> FindLocal(string folder)
    {
        ArgumentNullException.ThrowIfNull(folder);
        try
        {
            return [.. ThemeFileRule.PickPerLanguage(Directory.EnumerateFiles(folder), f => Path.GetFileName(f))
                .Select(p => new LocalTheme(p.Language, p.File, new FileInfo(p.File).Length))];
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return [];
        }
    }

    /// <summary>The cache name of a tvthemes download, <c>null</c> for an invalid TVDB id.</summary>
    public static string? DownloadNameFor(string? tvdbId) => tvdbId is not null && TvdbId().IsMatch(tvdbId) ? tvdbId + ".mp3" : null;

    /// <summary>The cache name of another source's download, <c>null</c> for a media type outside <see cref="MediaTypes"/>.</summary>
    public static string? DownloadNameFor(string sourceName, Uri url, string? mediaType)
    {
        ArgumentNullException.ThrowIfNull(sourceName);
        ArgumentNullException.ThrowIfNull(url);
        if (mediaType is null || !MediaTypes.TryGetValue(mediaType, out var extension))
            return null;
        var hash = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(sourceName + url.AbsoluteUri)));
        return hash[..16] + extension;
    }

    /// <summary>The size of the cached download <paramref name="name"/>, <c>null</c> when it is not in the cache.</summary>
    public long? CachedSize(string name)
    {
        var file = new FileInfo(DownloadPath(name));
        return file.Exists ? file.Length : null;
    }

    /// <summary>Downloads <paramref name="url"/> into the cache as <paramref name="name"/>. The size, <c>null</c> = not available (the caller remembers it).</summary>
    public async Task<long?> DownloadAsync(Uri url, string name, string mediaType, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(url);
        byte[] data;
        try
        {
            data = await downloader.DownloadAsync(url, MaxDownloadBytes, mediaType, cancellationToken).ConfigureAwait(false);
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

    /// <summary>Full path in the cache, only below <see cref="Root"/>.</summary>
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
