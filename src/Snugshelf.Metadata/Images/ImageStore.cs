using System.Security.Cryptography;
using System.Text;
using Microsoft.Extensions.Logging;
using SkiaSharp;
using Snugshelf.Core.Configuration;
using Snugshelf.Core.Entities;
using Snugshelf.Core.Metadata;

namespace Snugshelf.Metadata.Images;

/// <summary>Ausgabeformat von <c>GET /images/{id}</c>.</summary>
public enum ImageOutputFormat
{
    Webp,
    Jpeg,
}

/// <summary>Ein gespeichertes Original: Pfad relativ zu <c>/cache/images</c> und BlurHash.</summary>
public sealed record StoredImage(string Path, string BlurHash);

/// <summary>
/// Bilder-Cache in <c>{Paths:Cache}/images</c> (ARCHITECTURE §5). Originale liegen unter <c>{itemId}/{art}-{hash}</c>,
/// der Hash stammt aus der Quelle (URL bzw. lokaler Pfad mit Größe und MTime): Ein Refresh mit derselben Quelle lädt
/// nichts neu. Größen entstehen erst beim Abruf, nur in festen Breiten, unter <c>sizes/</c>.
/// </summary>
public sealed partial class ImageStore(SnugshelfSettings settings, ILogger<ImageStore> logger) : IImageFiles
{
    /// <summary>Feste Breiten, andere Werte werden aufgerundet (Cache nicht flutbar).</summary>
    public static IReadOnlyList<int> Widths { get; } = [160, 320, 640, 1280, 1920];

    /// <summary>Größere Quellen lehnt der Cache ab (Dekompressionsbomben).</summary>
    public const int MaxSourcePixels = 100_000_000;

    private const int BlurHashWidth = 32;

    public string Root => Path.Combine(settings.Paths.Cache, "images");

    public static int NormalizeWidth(int? width) =>
        width is null or <= 0 ? Widths[^1] : Widths.FirstOrDefault(w => w >= width.Value, Widths[^1]);

    public static string RelativePathFor(Guid itemId, ImageKind kind, string sourceKey)
    {
        ArgumentNullException.ThrowIfNull(sourceKey);
        return $"{itemId:N}/{kind.ToString().ToLowerInvariant()}-{Hash(sourceKey)}";
    }

    public bool Exists(string relativePath) => File.Exists(FullPath(relativePath));

    /// <summary>Prüft, dass <paramref name="data"/> ein Bild ist, und speichert es als Original. <c>null</c>, wenn nicht lesbar.</summary>
    public Task<StoredImage?> StoreAsync(Guid itemId, ImageKind kind, string sourceKey, byte[] data, CancellationToken cancellationToken) =>
        StoreAtAsync(RelativePathFor(itemId, kind, sourceKey), sourceKey, data, cancellationToken);

    /// <summary>
    /// Content-addressed photo of a person (D162): the same stored photo <paramref name="stored"/> of
    /// <paramref name="providerId"/> is the same file for every person row, so a second title or person with it downloads
    /// nothing. The path hashes <see cref="ProviderImageKeys.CacheSource"/> (a TMDB path as before, D169 (13)).
    /// </summary>
    public static string PersonPhotoPathFor(string providerId, string stored) =>
        $"{PeopleFolder}/{Hash(ProviderImageKeys.CacheSource(providerId, stored))}";

    /// <summary>Folder of the person photos below <see cref="Root"/>, also below <see cref="SizesFolder"/>.</summary>
    public const string PeopleFolder = "people";

    /// <summary>Folder of the sized copies below <see cref="Root"/>: <c>sizes/{original}-{width}.{webp|jpg}</c>.</summary>
    public const string SizesFolder = "sizes";

    /// <summary>Like <see cref="StoreAsync"/> at <see cref="PersonPhotoPathFor"/>; <c>null</c> when not readable.</summary>
    public Task<StoredImage?> StorePersonPhotoAsync(string providerId, string stored, byte[] data, CancellationToken cancellationToken) =>
        StoreAtAsync(PersonPhotoPathFor(providerId, stored), stored, data, cancellationToken);

    /// <summary>BlurHash of an original already in the cache; <c>null</c> when it is missing or not readable.</summary>
    public async Task<string?> BlurHashOfAsync(string relativePath, CancellationToken cancellationToken)
    {
        byte[] data;
        try
        {
            data = await File.ReadAllBytesAsync(FullPath(relativePath), cancellationToken).ConfigureAwait(false);
        }
        catch (Exception e) when (e is FileNotFoundException or DirectoryNotFoundException)
        {
            return null;
        }
        return Encode(data, relativePath);
    }

    private async Task<StoredImage?> StoreAtAsync(string relative, string source, byte[] data, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(data);
        if (Encode(data, source) is not { } blurHash)
            return null;
        await WriteAtomicAsync(FullPath(relative), data, cancellationToken).ConfigureAwait(false);
        return new StoredImage(relative, blurHash);
    }

    /// <summary>BlurHash of <paramref name="data"/>, <c>null</c> when it is no image or too large to decode.</summary>
    private string? Encode(byte[] data, string source)
    {
        using (var codec = SKCodec.Create(new SKMemoryStream(data)))
        {
            if (codec is null || (long)codec.Info.Width * codec.Info.Height > MaxSourcePixels)
            {
                LogUnreadable(logger, source);
                return null;
            }
        }
        using var image = SKBitmap.Decode(data);
        if (image is null)
        {
            LogUnreadable(logger, source);
            return null;
        }
        using var small = Resize(image, BlurHashWidth);
        return BlurHash.Encode(small);
    }

    private static string Hash(string value) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(value)))[..16];

    /// <summary>Datei in der festen Breite (nie größer als die Quelle) und im Format, erzeugt beim ersten Abruf. <c>null</c>, wenn das Original fehlt.</summary>
    public async Task<string?> GetSizedAsync(string relativePath, int width, ImageOutputFormat format, CancellationToken cancellationToken)
    {
        var original = FullPath(relativePath);
        if (!File.Exists(original))
            return null;
        var extension = format == ImageOutputFormat.Jpeg ? "jpg" : "webp";
        var sized = FullPath(Path.Combine(SizesFolder, $"{relativePath}-{NormalizeWidth(width)}.{extension}"));
        if (File.Exists(sized))
            return sized;

        var bytes = await File.ReadAllBytesAsync(original, cancellationToken).ConfigureAwait(false);
        using var image = SKBitmap.Decode(bytes);
        if (image is null)
            return null;
        var target = NormalizeWidth(width);
        using var scaled = image.Width > target ? Resize(image, target) : image.Copy();
        using var encoded = scaled.Encode(format == ImageOutputFormat.Jpeg ? SKEncodedImageFormat.Jpeg : SKEncodedImageFormat.Webp,
            format == ImageOutputFormat.Jpeg ? 85 : 80);
        await WriteAtomicAsync(sized, encoded.ToArray(), cancellationToken).ConfigureAwait(false);
        return sized;
    }

    public void Delete(IEnumerable<string> relativePaths)
    {
        ArgumentNullException.ThrowIfNull(relativePaths);
        foreach (var relative in relativePaths)
        {
            try
            {
                var original = FullPath(relative);
                if (File.Exists(original))
                    File.Delete(original);
                var sized = FullPath(Path.Combine(SizesFolder, relative));
                var folder = Path.GetDirectoryName(sized);
                if (folder is not null && Directory.Exists(folder))
                {
                    foreach (var file in Directory.EnumerateFiles(folder, Path.GetFileName(sized) + "-*"))
                        File.Delete(file);
                }
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException)
            {
                LogDeleteFailed(logger, e, relative);
            }
        }
    }

    /// <summary>Auf <paramref name="width"/> Pixel Breite, Höhe nach Seitenverhältnis (mindestens 1).</summary>
    private static SKBitmap Resize(SKBitmap image, int width)
    {
        var height = Math.Max(1, (int)Math.Round((double)image.Height * width / image.Width));
        return image.Resize(new SKImageInfo(width, height, SKColorType.Rgba8888, SKAlphaType.Premul), new SKSamplingOptions(SKCubicResampler.Mitchell))
            ?? throw new InvalidOperationException("Image could not be resized.");
    }

    /// <summary>Nur Pfade unterhalb von <see cref="Root"/>, alles andere ist ein Programmierfehler.</summary>
    private string FullPath(string relativePath)
    {
        var root = Path.GetFullPath(Root);
        var full = Path.GetFullPath(Path.Combine(root, relativePath));
        if (!full.StartsWith(root + Path.DirectorySeparatorChar, StringComparison.Ordinal))
            throw new ArgumentException($"Image path '{relativePath}' leaves the cache.", nameof(relativePath));
        return full;
    }

    private static async Task WriteAtomicAsync(string path, byte[] data, CancellationToken cancellationToken)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        await File.WriteAllBytesAsync(temporary, data, cancellationToken).ConfigureAwait(false);
        File.Move(temporary, path, overwrite: true);
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "Image from {Source} is not readable, skipped")]
    private static partial void LogUnreadable(ILogger logger, string source);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Could not delete cached image {Path}")]
    private static partial void LogDeleteFailed(ILogger logger, Exception exception, string path);
}
