using System.Collections.Concurrent;
using System.Globalization;
using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.Extensions.Logging;
using Snugshelf.Core.Configuration;
using Snugshelf.Core.Playback;
using Snugshelf.Streaming.Ffmpeg;

namespace Snugshelf.Streaming.Subtitles;

/// <summary>A font attachment of a media file: content hash (sha256), blob extension, size and sfnt names.</summary>
public sealed record FontAttachment(string Hash, string Extension, long Size, IReadOnlyList<string> Names)
{
    /// <summary>File name of the blob under <c>fonts/blobs</c>.</summary>
    public string BlobName => Hash + Extension;
}

/// <summary>A font found by <see cref="IFontAttachments.FindAsync"/>: the stored blob and its entry.</summary>
public sealed record FontBlob(string Path, FontAttachment Font);

/// <summary>Caps per media file (D134); the rest is skipped with one warning.</summary>
public sealed record FontAttachmentLimits(int MaxFonts = 200, long MaxBytes = 256L * 1024 * 1024)
{
    public static FontAttachmentLimits Default { get; } = new();
}

/// <summary>
/// Font attachments of Matroska/WebM media files for libass in the player (D134), content-addressed under
/// <c>{Paths:Cache}/fonts</c>: <c>blobs/{sha256}{ext}</c> shared by every file with the same font, an index
/// <c>files/{mediaFileId:N}-{mtime:x}.json</c> per media file.
/// </summary>
public interface IFontAttachments
{
    /// <summary>Folder of the font cache.</summary>
    string Root { get; }

    /// <summary>
    /// Fonts of the media file in attachment order (extracted on first need). Not Matroska/WebM, missing file, missing
    /// tools or a failing ffprobe/ffmpeg: empty.
    /// </summary>
    Task<IReadOnlyList<FontAttachment>> GetAsync(Guid mediaFileId, string path, CancellationToken cancellationToken);

    /// <summary>
    /// The font with <paramref name="hash"/> of the media file, <c>null</c> when the file has none. An entry whose blob is
    /// gone deletes the index (rebuilt on the next <see cref="GetAsync"/>) and answers <c>null</c>.
    /// </summary>
    Task<FontBlob?> FindAsync(Guid mediaFileId, string path, string hash, CancellationToken cancellationToken);

    /// <summary>Blob file names referenced by any index right now (cleanup).</summary>
    IReadOnlySet<string> ReferencedBlobs();
}

/// <summary>
/// Extraction: ffprobe lists the attachment streams (<c>filename</c>, <c>mimetype</c> tags), one ffmpeg run dumps every
/// font candidate to an explicit path in a temporary folder (never the <c>filename</c> tag), the bytes must start with an
/// sfnt/WOFF signature. At most one extraction per index key at a time. A hit renews the mtime of index and blobs at most
/// once a day; a blob that already exists gets a fresh mtime before the index is written, so the cleanup (which checks
/// the blob mtime again right before deleting) never removes a blob a new index refers to.
/// </summary>
public sealed partial class FontAttachments(SnugshelfSettings settings, TimeProvider time, FontAttachmentLimits limits, ILogger<FontAttachments> logger)
    : IFontAttachments
{
    public const string BlobsFolder = "blobs";
    public const string IndexFolder = "files";
    public const string TempFolder = "tmp";

    private static readonly TimeSpan Timeout = TimeSpan.FromMinutes(5);
    private static readonly TimeSpan TouchInterval = TimeSpan.FromDays(1);
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    private static readonly string[] FontExtensions = [".ttf", ".otf", ".ttc", ".woff", ".woff2"];

    private static readonly string[] FontMimeTypes =
    [
        "application/x-truetype-font", "application/x-font-ttf", "application/x-font-otf", "application/vnd.ms-opentype",
        "application/font-sfnt", "application/font-woff",
    ];

    private readonly Dictionary<string, Task<IReadOnlyList<FontAttachment>>> _running = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, bool> _warned = new(StringComparer.Ordinal);
    private long _processes;

    public string Root => Path.Combine(settings.Paths.Cache, "fonts");

    /// <summary>Started ffprobe/ffmpeg processes since the start (tests).</summary>
    public long Processes => Interlocked.Read(ref _processes);

    /// <summary>Only Matroska and WebM carry font attachments.</summary>
    public static bool CanCarryFonts(string path) =>
        MediaCodecNames.Container(Path.GetExtension(path)) is MediaContainers.Mkv or MediaContainers.Webm;

    /// <summary>Content type of a blob by its extension.</summary>
    public static string ContentType(string extension) => extension switch
    {
        ".otf" => "font/otf",
        ".ttc" => "font/collection",
        ".woff" => "font/woff",
        ".woff2" => "font/woff2",
        _ => "font/ttf",
    };

    public async Task<IReadOnlyList<FontAttachment>> GetAsync(Guid mediaFileId, string path, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(path);
        if (!CanCarryFonts(path))
            return [];
        var info = new FileInfo(path);
        if (!info.Exists)
            return [];
        var key = $"{mediaFileId:N}-{info.LastWriteTimeUtc.Ticks.ToString("x", CultureInfo.InvariantCulture)}";
        if (ReadIndex(IndexPath(key)) is { } hit)
        {
            TouchDaily(IndexPath(key), hit);
            return hit;
        }

        Task<IReadOnlyList<FontAttachment>> running;
        lock (_running)
        {
            if (!_running.TryGetValue(key, out running!))
            {
                running = RunOnceAsync(key, path);
                _running[key] = running;
            }
        }
        return await running.WaitAsync(cancellationToken).ConfigureAwait(false);
    }

    public async Task<FontBlob?> FindAsync(Guid mediaFileId, string path, string hash, CancellationToken cancellationToken)
    {
        var fonts = await GetAsync(mediaFileId, path, cancellationToken).ConfigureAwait(false);
        if (fonts.FirstOrDefault(f => string.Equals(f.Hash, hash, StringComparison.Ordinal)) is not { } font)
            return null;
        var blob = Path.Combine(Root, BlobsFolder, font.BlobName);
        if (File.Exists(blob))
            return new FontBlob(blob, font);
        var info = new FileInfo(path);
        TryDelete(IndexPath($"{mediaFileId:N}-{info.LastWriteTimeUtc.Ticks.ToString("x", CultureInfo.InvariantCulture)}"));
        return null;
    }

    public IReadOnlySet<string> ReferencedBlobs()
    {
        var referenced = new HashSet<string>(StringComparer.Ordinal);
        var folder = new DirectoryInfo(Path.Combine(Root, IndexFolder));
        if (!folder.Exists)
            return referenced;
        foreach (var index in folder.EnumerateFiles("*.json"))
        {
            foreach (var font in ReadIndex(index.FullName) ?? [])
                referenced.Add(font.BlobName);
        }
        return referenced;
    }

    private string IndexPath(string key) => Path.Combine(Root, IndexFolder, key + ".json");

    private async Task<IReadOnlyList<FontAttachment>> RunOnceAsync(string key, string path)
    {
        try
        {
            await Task.Yield();
            return ReadIndex(IndexPath(key)) ?? await ExtractAsync(key, path).ConfigureAwait(false);
        }
        finally
        {
            lock (_running)
                _running.Remove(key);
        }
    }

    private async Task<IReadOnlyList<FontAttachment>> ExtractAsync(string key, string path)
    {
        if (FfmpegTools.Ffprobe is not { } ffprobe || FfmpegTools.Ffmpeg is not { } ffmpeg)
        {
            WarnOnce(key, path, "ffmpeg or ffprobe not found");
            return [];
        }
        Interlocked.Increment(ref _processes);
        var probe = await FfmpegTools.RunAsync(ffprobe,
            ["-v", "error", "-select_streams", "t", "-show_entries", "stream=index:stream_tags=filename,mimetype", "-of", "json", path],
            Timeout, CancellationToken.None).ConfigureAwait(false);
        if (probe.TimedOut || probe.ExitCode != 0 || Candidates(probe.Output) is not { } candidates)
        {
            WarnOnce(key, path, probe.TimedOut ? "ffprobe timeout" : "ffprobe failed");
            return [];
        }

        var fonts = new List<FontAttachment>();
        if (candidates.Count > 0)
        {
            var temp = Path.Combine(Root, TempFolder, Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(temp);
            try
            {
                List<string> args = ["-hide_banner", "-loglevel", "error", "-nostdin", "-y"];
                for (var i = 0; i < candidates.Count; i++)
                    args.AddRange([$"-dump_attachment:{candidates[i].Index.ToString(CultureInfo.InvariantCulture)}", DumpPath(temp, i)]);
                args.AddRange(["-i", path, "-t", "0", "-f", "null", "-"]);
                Interlocked.Increment(ref _processes);
                // The exit code is not checked: ffmpeg writes the attachments but fails the null output of a file without
                // audio or video (measured with ffmpeg 9.0); each dumped file is checked instead.
                var dump = await FfmpegTools.RunAsync(ffmpeg, args, Timeout, CancellationToken.None).ConfigureAwait(false);
                if (dump.TimedOut || !Enumerable.Range(0, candidates.Count).Any(i => File.Exists(DumpPath(temp, i))))
                {
                    // No index: the next request tries again instead of serving an empty list for good.
                    WarnOnce(key, path, dump.TimedOut ? "ffmpeg timeout" : "ffmpeg wrote no attachment");
                    return [];
                }
                fonts = await StoreAsync(key, path, temp, candidates).ConfigureAwait(false);
            }
            finally
            {
                TryDeleteFolder(temp);
            }
        }

        WriteIndex(key, fonts);
        return fonts;
    }

    private async Task<List<FontAttachment>> StoreAsync(string key, string path, string temp, List<Candidate> candidates)
    {
        var blobs = Path.Combine(Root, BlobsFolder);
        Directory.CreateDirectory(blobs);
        var fonts = new List<FontAttachment>();
        var total = 0L;
        var skipped = false;
        for (var i = 0; i < candidates.Count; i++)
        {
            var dumped = new FileInfo(DumpPath(temp, i));
            if (!dumped.Exists)
                continue;
            if (fonts.Count >= limits.MaxFonts || total + dumped.Length > limits.MaxBytes)
            {
                skipped = true;
                continue;
            }
            var bytes = await File.ReadAllBytesAsync(dumped.FullName).ConfigureAwait(false);
            if (!FontNames.HasFontSignature(bytes))
                continue;
            var font = new FontAttachment(Convert.ToHexStringLower(SHA256.HashData(bytes)), ExtensionOf(candidates[i]), bytes.Length,
                FontNames.Read(bytes));
            var blob = Path.Combine(blobs, font.BlobName);
            if (!File.Exists(blob))
            {
                try
                {
                    File.Move(dumped.FullName, blob, overwrite: false);
                }
                catch (IOException) when (File.Exists(blob))
                {
                    // Stored by a parallel extraction of another media file with the same font.
                }
            }
            SetTime(blob);
            fonts.Add(font);
            total += bytes.Length;
        }
        if (skipped)
            LogCapped(logger, key, path, limits.MaxFonts, limits.MaxBytes);
        return fonts;
    }

    private static string DumpPath(string temp, int n) => Path.Combine(temp, n.ToString(CultureInfo.InvariantCulture) + ".bin");

    private void WriteIndex(string key, List<FontAttachment> fonts)
    {
        var target = IndexPath(key);
        Directory.CreateDirectory(Path.GetDirectoryName(target)!);
        var temp = target + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            File.WriteAllBytes(temp, JsonSerializer.SerializeToUtf8Bytes(fonts, Json));
            File.Move(temp, target, overwrite: true);
            SetTime(target);
        }
        finally
        {
            TryDelete(temp);
        }
    }

    private static List<FontAttachment>? ReadIndex(string path)
    {
        try
        {
            return File.Exists(path) ? JsonSerializer.Deserialize<List<FontAttachment>>(File.ReadAllBytes(path), Json) : null;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException)
        {
            return null;
        }
    }

    private void TouchDaily(string index, IReadOnlyList<FontAttachment> fonts)
    {
        var now = time.GetUtcNow().UtcDateTime;
        if (!File.Exists(index) || now - File.GetLastWriteTimeUtc(index) <= TouchInterval)
            return;
        SetTime(index);
        foreach (var font in fonts)
            SetTime(Path.Combine(Root, BlobsFolder, font.BlobName));
    }

    private void SetTime(string path)
    {
        try
        {
            if (File.Exists(path))
                File.SetLastWriteTimeUtc(path, time.GetUtcNow().UtcDateTime);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            // Deleted meanwhile or read-only: the cleanup or the next request settles it.
        }
    }

    private sealed record Candidate(int Index, string? FileName, string? MimeType);

    /// <summary>Attachment streams that may be fonts (mimetype or extension), <c>null</c> for unreadable ffprobe output.</summary>
    private static List<Candidate>? Candidates(string output)
    {
        try
        {
            using var document = JsonDocument.Parse(output);
            var candidates = new List<Candidate>();
            if (!document.RootElement.TryGetProperty("streams", out var streams))
                return candidates;
            foreach (var stream in streams.EnumerateArray())
            {
                if (!stream.TryGetProperty("index", out var index) || !index.TryGetInt32(out var number))
                    continue;
                string? Tag(string name) =>
                    stream.TryGetProperty("tags", out var tags) && tags.TryGetProperty(name, out var value) ? value.GetString() : null;
                var candidate = new Candidate(number, Tag("filename"), Tag("mimetype"));
                if (IsFontMimeType(candidate.MimeType) || FontExtensions.Contains(Extension(candidate.FileName)))
                    candidates.Add(candidate);
            }
            return [.. candidates.OrderBy(c => c.Index)];
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static bool IsFontMimeType(string? mime) =>
        mime is not null && (mime.StartsWith("font/", StringComparison.OrdinalIgnoreCase) || FontMimeTypes.Contains(mime, StringComparer.OrdinalIgnoreCase));

    private static string Extension(string? fileName) =>
        string.IsNullOrEmpty(fileName) ? string.Empty : Path.GetExtension(fileName).ToLowerInvariant();

    /// <summary>Blob extension: the whitelisted extension of the file name, else from the mimetype, else <c>.ttf</c>.</summary>
    private static string ExtensionOf(Candidate candidate)
    {
        var extension = Extension(candidate.FileName);
        if (FontExtensions.Contains(extension))
            return extension;
        return candidate.MimeType?.ToLowerInvariant() switch
        {
            "font/otf" or "application/x-font-otf" or "application/vnd.ms-opentype" => ".otf",
            "font/collection" => ".ttc",
            "font/woff" or "application/font-woff" => ".woff",
            "font/woff2" => ".woff2",
            _ => ".ttf",
        };
    }

    private void WarnOnce(string key, string path, string error)
    {
        if (_warned.TryAdd(key, true))
            LogExtractionFailed(logger, path, error);
    }

    private static void TryDelete(string path)
    {
        try
        {
            File.Delete(path);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            // The cleanup removes leftovers.
        }
    }

    private static void TryDeleteFolder(string path)
    {
        try
        {
            Directory.Delete(path, recursive: true);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            // The cleanup removes temporary folders after a day.
        }
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "Font attachments of {Path} not available: {Error}")]
    private static partial void LogExtractionFailed(ILogger logger, string path, string error);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Font attachments of {Key} ({Path}) capped at {MaxFonts} fonts or {MaxBytes} bytes, the rest skipped")]
    private static partial void LogCapped(ILogger logger, string key, string path, int maxFonts, long maxBytes);
}
