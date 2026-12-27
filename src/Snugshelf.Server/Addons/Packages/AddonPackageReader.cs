using System.IO.Compression;
using System.Security.Cryptography;
using Snugshelf.Core.Configuration;

namespace Snugshelf.Server.Addons.Packages;

/// <summary>Limits of one extraction (D174): entry count and extracted total, counted while streaming.</summary>
public sealed record AddonPackageLimits(long MaxExtractedBytes, int MaxEntries = AddonPackageLimits.DefaultMaxEntries)
{
    public const int DefaultMaxEntries = 10000;

    /// <summary>The limits for a package size limit of <paramref name="maxPackageMiB"/>: extracted total 4 x that.</summary>
    public static AddonPackageLimits ForMaxPackageMiB(int maxPackageMiB) => new(4L * maxPackageMiB * 1024 * 1024);

    /// <summary>The default package size limit of ADDONS.md 7.3 in MiB (the default of <c>Addons:MaxPackageMiB</c>).</summary>
    public static int DefaultMaxPackageMiB { get; } = new AddonsSettings().MaxPackageMiB;

    /// <summary>The extraction limits for <see cref="DefaultMaxPackageMiB"/>, independent of the configured setting.</summary>
    public static AddonPackageLimits Default { get; } = ForMaxPackageMiB(DefaultMaxPackageMiB);
}

/// <summary>Site text keys of <c>addon.package_invalid</c> the reader can return.</summary>
public static class AddonPackageRefusalReasons
{
    public const string Path = "path";
    public const string Link = "link";
    public const string Duplicate = "duplicate";
    public const string Entries = "entries";
    public const string ExtractedSize = "extracted_size";
    public const string ManifestMissing = "manifest_missing";

    /// <summary>The file is no readable zip archive.</summary>
    public const string Archive = "archive";
}

public abstract record AddonPackageResult;

/// <summary>
/// An extracted package: the <c>addon.json</c> bytes, every file with its hash (root <c>signature.json</c> included),
/// the signed text and digest, and the root <c>signature.json</c> bytes when present.
/// </summary>
public sealed record AddonPackageExtracted(
    byte[] Manifest,
    IReadOnlyList<AddonPackageFile> Files,
    AddonContent Content,
    byte[]? SignatureJson) : AddonPackageResult;

/// <summary>A refused package; <see cref="Reason"/> is one of <see cref="AddonPackageRefusalReasons"/>.</summary>
public sealed record AddonPackageRefused(string Reason) : AddonPackageResult;

/// <summary>
/// Opens a <c>.snugaddon</c> zip and extracts it into a staging folder (D174, WP 5): no absolute paths, <c>..</c> or
/// <c>.</c> segments, backslashes or drive letters, no link entries, no duplicate names (case-insensitive), at most
/// <see cref="AddonPackageLimits.MaxEntries"/> entries and <see cref="AddonPackageLimits.MaxExtractedBytes"/> in all,
/// and a root <c>addon.json</c>. A refused or failed extraction removes the staging folder.
/// </summary>
public static class AddonPackageReader
{
    private const int UnixFileTypeMask = 0xF000;
    private const int UnixRegularFile = 0x8000;
    private const int UnixDirectory = 0x4000;
    private const int WindowsReparsePoint = 0x400;

    /// <summary>
    /// Extracts <paramref name="package"/> into <paramref name="stagingFolder"/>, which must not exist or be empty.
    /// </summary>
    public static async Task<AddonPackageResult> ExtractAsync(
        Stream package, string stagingFolder, AddonPackageLimits limits, CancellationToken ct)
    {
        var root = Path.GetFullPath(stagingFolder);
        if (Directory.Exists(root) && Directory.EnumerateFileSystemEntries(root).Any())
        {
            throw new IOException($"The staging folder {root} is not empty.");
        }
        try
        {
            var result = await ExtractCoreAsync(package, root, limits, ct);
            if (result is AddonPackageRefused)
            {
                DeleteFolder(root);
            }
            return result;
        }
        catch
        {
            DeleteFolder(root);
            throw;
        }
    }

    private static async Task<AddonPackageResult> ExtractCoreAsync(
        Stream package, string root, AddonPackageLimits limits, CancellationToken ct)
    {
        ZipArchive zip;
        try
        {
            zip = await ZipArchive.CreateAsync(package, ZipArchiveMode.Read, leaveOpen: true, entryNameEncoding: null, ct);
        }
        catch (InvalidDataException)
        {
            return new AddonPackageRefused(AddonPackageRefusalReasons.Archive);
        }
        await using (zip)
        {
            IReadOnlyList<ZipArchiveEntry> entries;
            try
            {
                entries = zip.Entries;
            }
            catch (InvalidDataException)
            {
                return new AddonPackageRefused(AddonPackageRefusalReasons.Archive);
            }
            if (entries.Count > limits.MaxEntries)
            {
                return new AddonPackageRefused(AddonPackageRefusalReasons.Entries);
            }
            if (Check(entries) is { } refusal)
            {
                return new AddonPackageRefused(refusal);
            }

            Directory.CreateDirectory(root);
            var files = new List<AddonPackageFile>();
            byte[]? manifest = null;
            byte[]? signature = null;
            long total = 0;
            var buffer = new byte[81920];
            foreach (var entry in entries)
            {
                var target = Path.Combine(root, entry.FullName.TrimEnd('/'));
                if (entry.FullName.EndsWith('/'))
                {
                    Directory.CreateDirectory(target);
                    continue;
                }
                Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
                var keep = entry.FullName is AddonContentDigest.ManifestFile or AddonContentDigest.SignatureFile
                    ? new MemoryStream()
                    : null;
                long size = 0;
                try
                {
                    await using var source = await entry.OpenAsync(ct);
                    await using var output = new FileStream(target, FileMode.CreateNew, FileAccess.Write, FileShare.None, 0, useAsync: true);
                    int read;
                    while ((read = await source.ReadAsync(buffer, ct)) > 0)
                    {
                        total += read;
                        if (total > limits.MaxExtractedBytes)
                        {
                            return new AddonPackageRefused(AddonPackageRefusalReasons.ExtractedSize);
                        }
                        size += read;
                        hash.AppendData(buffer, 0, read);
                        await output.WriteAsync(buffer.AsMemory(0, read), ct);
                        keep?.Write(buffer, 0, read);
                    }
                }
                catch (InvalidDataException)
                {
                    return new AddonPackageRefused(AddonPackageRefusalReasons.Archive);
                }
                files.Add(new AddonPackageFile(entry.FullName, Convert.ToHexStringLower(hash.GetHashAndReset()), size));
                if (entry.FullName == AddonContentDigest.ManifestFile)
                {
                    manifest = keep!.ToArray();
                }
                else if (entry.FullName == AddonContentDigest.SignatureFile)
                {
                    signature = keep!.ToArray();
                }
            }
            return new AddonPackageExtracted(manifest!, files, AddonContentDigest.FromFiles(files), signature);
        }
    }

    private static string? Check(IReadOnlyList<ZipArchiveEntry> entries)
    {
        var filePaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var folderPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var hasManifest = false;
        foreach (var entry in entries)
        {
            var isFolder = entry.FullName.EndsWith('/');
            var path = isFolder ? entry.FullName[..^1] : entry.FullName;
            if (!IsSafePath(path))
            {
                return AddonPackageRefusalReasons.Path;
            }
            if (IsLink(entry.ExternalAttributes, isFolder))
            {
                return AddonPackageRefusalReasons.Link;
            }
            var segments = path.Split('/');
            for (var i = 1; i < segments.Length; i++)
            {
                folderPaths.Add(string.Join('/', segments[..i]));
            }
            if (isFolder)
            {
                folderPaths.Add(path);
            }
            else if (!filePaths.Add(path))
            {
                return AddonPackageRefusalReasons.Duplicate;
            }
            hasManifest |= !isFolder && path == AddonContentDigest.ManifestFile;
        }
        if (filePaths.Overlaps(folderPaths))
        {
            return AddonPackageRefusalReasons.Duplicate;
        }
        return hasManifest ? null : AddonPackageRefusalReasons.ManifestMissing;
    }

    private static bool IsSafePath(string path)
    {
        if (path.Length == 0 || path.StartsWith('/') || path.Contains('\\') || path.Contains('\0'))
        {
            return false;
        }
        if (path.Length >= 2 && char.IsAsciiLetter(path[0]) && path[1] == ':')
        {
            return false;
        }
        return path.Split('/').All(s => s.Length > 0 && s != "." && s != "..");
    }

    private static bool IsLink(int externalAttributes, bool isFolder)
    {
        if ((externalAttributes & WindowsReparsePoint) != 0)
        {
            return true;
        }
        var unixType = (externalAttributes >> 16) & UnixFileTypeMask;
        return unixType != 0 && unixType != (isFolder ? UnixDirectory : UnixRegularFile);
    }

    private static void DeleteFolder(string root)
    {
        if (Directory.Exists(root))
        {
            Directory.Delete(root, recursive: true);
        }
    }
}
