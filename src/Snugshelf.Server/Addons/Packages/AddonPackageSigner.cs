using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Org.BouncyCastle.Crypto.Signers;

namespace Snugshelf.Server.Addons.Packages;

/// <summary>
/// Signs addon packages (D175, ADDONS.md 7.3 (3)): Ed25519 over the signed text of <see cref="AddonContentDigest"/>,
/// written as the root <c>signature.json</c> the verification of <see cref="AddonSignature"/> reads.
/// </summary>
public static class AddonPackageSigner
{
    private static readonly DateTimeOffset EntryTime = new(2000, 1, 1, 0, 0, 0, TimeSpan.Zero);

    /// <summary>The <c>signature.json</c> text <c>{ "key", "signature" }</c> signing <paramref name="signedText"/>.</summary>
    public static string SignatureJson(string signedText, AddonSigningKey key)
    {
        ArgumentNullException.ThrowIfNull(signedText);
        ArgumentNullException.ThrowIfNull(key);
        var signer = new Ed25519Signer();
        signer.Init(true, key.Parameters);
        var message = Encoding.UTF8.GetBytes(signedText);
        signer.BlockUpdate(message, 0, message.Length);
        return JsonSerializer.Serialize(new SignatureFile(key.PublicKey.Fingerprint, Convert.ToBase64String(signer.GenerateSignature())));
    }

    /// <summary>
    /// Writes the package of <paramref name="folder"/> (every file below it, paths with <c>/</c> in ordinal order, then
    /// the root <c>signature.json</c>) to <paramref name="output"/> and returns its content; a given
    /// <paramref name="manifest"/> is packed as <c>addon.json</c> instead of the folder's file. Throws
    /// <see cref="InvalidDataException"/> when the folder has no <c>addon.json</c> or already a root <c>signature.json</c>.
    /// </summary>
    public static async Task<AddonContent> PackAsync(string folder, AddonSigningKey key, Stream output, CancellationToken ct, string? manifest = null)
    {
        ArgumentNullException.ThrowIfNull(folder);
        ArgumentNullException.ThrowIfNull(key);
        ArgumentNullException.ThrowIfNull(output);
        var root = Path.GetFullPath(folder);
        var paths = Directory.EnumerateFiles(root, "*", new EnumerationOptions
            {
                RecurseSubdirectories = true,
                AttributesToSkip = 0,
                IgnoreInaccessible = false,
            })
            .Select(path => (Full: path, Relative: Path.GetRelativePath(root, path).Replace(Path.DirectorySeparatorChar, '/')))
            .OrderBy(p => p.Relative, StringComparer.Ordinal)
            .ToList();
        if (paths.Any(p => string.Equals(p.Relative, AddonContentDigest.SignatureFile, StringComparison.Ordinal)))
        {
            throw new InvalidDataException($"The folder already has a root {AddonContentDigest.SignatureFile}.");
        }
        if (!paths.Any(p => string.Equals(p.Relative, AddonContentDigest.ManifestFile, StringComparison.Ordinal)))
        {
            throw new InvalidDataException($"The folder has no {AddonContentDigest.ManifestFile}.");
        }

        await using var zip = await ZipArchive.CreateAsync(output, ZipArchiveMode.Create, leaveOpen: true, entryNameEncoding: null, ct);
        var files = new List<AddonPackageFile>(paths.Count);
        foreach (var (full, relative) in paths)
        {
            var entry = zip.CreateEntry(relative, CompressionLevel.Optimal);
            entry.LastWriteTime = EntryTime;
            await using Stream source = manifest is not null && string.Equals(relative, AddonContentDigest.ManifestFile, StringComparison.Ordinal)
                ? new MemoryStream(Encoding.UTF8.GetBytes(manifest))
                : File.OpenRead(full);
            await using var target = await entry.OpenAsync(ct);
            // Hash the bytes as they are written, so the signature covers exactly the packed content.
            var (hash, size) = await CopyHashedAsync(source, target, ct);
            files.Add(new AddonPackageFile(relative, hash, size));
        }
        var content = AddonContentDigest.FromFiles(files);
        var signature = zip.CreateEntry(AddonContentDigest.SignatureFile, CompressionLevel.Optimal);
        signature.LastWriteTime = EntryTime;
        await using (var stream = await signature.OpenAsync(ct))
        {
            await stream.WriteAsync(Encoding.UTF8.GetBytes(SignatureJson(content.SignedText, key)), ct);
        }
        return content;
    }

    private static async Task<(string Hash, long Size)> CopyHashedAsync(Stream source, Stream target, CancellationToken ct)
    {
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        var buffer = new byte[81920];
        long size = 0;
        int read;
        while ((read = await source.ReadAsync(buffer, ct)) > 0)
        {
            hash.AppendData(buffer, 0, read);
            await target.WriteAsync(buffer.AsMemory(0, read), ct);
            size += read;
        }
        return (Convert.ToHexStringLower(hash.GetHashAndReset()), size);
    }

    private sealed record SignatureFile(
        [property: JsonPropertyName("key")] string Key,
        [property: JsonPropertyName("signature")] string Signature);
}
