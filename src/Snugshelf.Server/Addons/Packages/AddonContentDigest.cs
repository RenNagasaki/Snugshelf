using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;

namespace Snugshelf.Server.Addons.Packages;

/// <summary>A file of an addon package: path with <c>/</c>, lowercase SHA-256 hex of its bytes and its size.</summary>
public sealed record AddonPackageFile(string Path, string Sha256, long Size);

/// <summary>The signed text of a package (D174) and its SHA-256 hex, the content digest.</summary>
public sealed record AddonContent(string SignedText, string Digest);

/// <summary>
/// The content digest of an addon package (D174, ADDONS.md 7.3): the SHA-256 of the signed text
/// <c>snugshelf-addon-v1</c>, <c>manifest &lt;sha256 of addon.json&gt;</c>, then <c>&lt;sha256&gt; &lt;path&gt;</c> per
/// file in ordinal path order, every line ending with <c>\n</c>; only the root <c>signature.json</c> is left out.
/// </summary>
public static class AddonContentDigest
{
    public const string Header = "snugshelf-addon-v1";
    public const string ManifestFile = "addon.json";
    public const string SignatureFile = "signature.json";

    /// <summary>Builds the signed text and digest from the file list; throws when <c>addon.json</c> is missing.</summary>
    public static AddonContent FromFiles(IEnumerable<AddonPackageFile> files)
    {
        var signed = files
            .Where(f => !string.Equals(f.Path, SignatureFile, StringComparison.Ordinal))
            .OrderBy(f => f.Path, StringComparer.Ordinal)
            .ToList();
        var manifest = signed.FirstOrDefault(f => string.Equals(f.Path, ManifestFile, StringComparison.Ordinal))
            ?? throw new InvalidDataException("The package has no addon.json.");
        var text = new StringBuilder();
        text.Append(Header).Append('\n');
        text.Append("manifest ").Append(manifest.Sha256).Append('\n');
        foreach (var file in signed)
        {
            text.Append(file.Sha256).Append(' ').Append(file.Path).Append('\n');
        }
        var signedText = text.ToString();
        return new AddonContent(signedText, Sha256Hex(Encoding.UTF8.GetBytes(signedText)));
    }

    /// <summary>Computes the digest of a package zip without extracting it (no path or size checks).</summary>
    public static async Task<AddonContent> FromZipAsync(Stream package, CancellationToken ct)
    {
        await using var zip = await ZipArchive.CreateAsync(package, ZipArchiveMode.Read, leaveOpen: true, entryNameEncoding: null, ct);
        var files = new List<AddonPackageFile>();
        foreach (var entry in zip.Entries)
        {
            if (entry.FullName.EndsWith('/'))
            {
                continue;
            }
            await using var stream = await entry.OpenAsync(ct);
            var (hash, size) = await HashAsync(stream, ct);
            files.Add(new AddonPackageFile(entry.FullName, hash, size));
        }
        return FromFiles(files);
    }

    /// <summary>Computes the digest of an extracted addon folder; every file below it counts.</summary>
    public static async Task<AddonContent> FromFolderAsync(string folder, CancellationToken ct)
    {
        var root = Path.GetFullPath(folder);
        var files = new List<AddonPackageFile>();
        foreach (var path in Directory.EnumerateFiles(root, "*", new EnumerationOptions
                 {
                     RecurseSubdirectories = true,
                     AttributesToSkip = 0,
                     IgnoreInaccessible = false,
                 }))
        {
            await using var stream = File.OpenRead(path);
            var (hash, size) = await HashAsync(stream, ct);
            files.Add(new AddonPackageFile(Path.GetRelativePath(root, path).Replace(Path.DirectorySeparatorChar, '/'), hash, size));
        }
        return FromFiles(files);
    }

    public static string Sha256Hex(ReadOnlySpan<byte> bytes) => Convert.ToHexStringLower(SHA256.HashData(bytes));

    private static async Task<(string Hash, long Size)> HashAsync(Stream stream, CancellationToken ct)
    {
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        var buffer = new byte[81920];
        long size = 0;
        int read;
        while ((read = await stream.ReadAsync(buffer, ct)) > 0)
        {
            hash.AppendData(buffer, 0, read);
            size += read;
        }
        return (Convert.ToHexStringLower(hash.GetHashAndReset()), size);
    }
}
