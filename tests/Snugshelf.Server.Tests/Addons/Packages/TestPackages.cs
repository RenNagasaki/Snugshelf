using System.IO.Compression;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Org.BouncyCastle.Crypto.Parameters;
using Org.BouncyCastle.Crypto.Signers;
using Org.BouncyCastle.X509;
using Snugshelf.Server.Addons.Packages;

namespace Snugshelf.Server.Tests.Addons.Packages;

/// <summary>An extra zip entry of a test package; malicious shapes come from the factory methods.</summary>
public sealed record TestPackageEntry(string Path, byte[] Content, int ExternalAttributes = 0)
{
    private const int UnixSymlink = 0xA1FF << 16;

    /// <summary>A regular file; any path, so also a zip slip (<c>../x</c>, <c>/x</c>) or a case-variant duplicate.</summary>
    public static TestPackageEntry File(string path, string content) => new(path, Encoding.UTF8.GetBytes(content));

    /// <summary>A Unix symlink entry pointing at <paramref name="target"/>.</summary>
    public static TestPackageEntry Link(string path, string target) => new(path, Encoding.UTF8.GetBytes(target), UnixSymlink);

    /// <summary>A file of <paramref name="size"/> zero bytes (compresses to almost nothing).</summary>
    public static TestPackageEntry Oversize(string path, int size) => new(path, new byte[size]);
}

/// <summary>Options of <see cref="TestPackages.Build"/>.</summary>
public sealed record TestPackageOptions
{
    /// <summary>Replaces <c>version</c> in <c>addon.json</c>; null keeps the folder's manifest bytes.</summary>
    public string? ManifestVersion { get; init; }

    /// <summary>Signs the package (root <c>signature.json</c>) over the folder files and the extra entries.</summary>
    public Ed25519PrivateKeyParameters? SigningKey { get; init; }

    /// <summary>Written as the root <c>signature.json</c> instead of a computed signature.</summary>
    public string? SignatureJson { get; init; }

    /// <summary>Leaves <c>addon.json</c> out of the package.</summary>
    public bool OmitManifest { get; init; }

    public IReadOnlyList<TestPackageEntry> ExtraEntries { get; init; } = [];
}

/// <summary>
/// Builds <c>.snugaddon</c> packages for tests from a folder (every file below it, paths with <c>/</c>), byte-identical
/// for equal input. Signing keys are BouncyCastle Ed25519 keys from <see cref="Key"/>.
/// </summary>
public static class TestPackages
{
    private static readonly DateTimeOffset EntryTime = new(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);

    public static byte[] Build(string folder, TestPackageOptions? options = null)
    {
        options ??= new TestPackageOptions();
        var entries = ReadFolder(folder, options);
        entries.AddRange(options.ExtraEntries);
        var signature = options.SignatureJson is { } json ? Encoding.UTF8.GetBytes(json)
            : options.SigningKey is { } key ? Sign(entries, key)
            : null;
        if (signature is not null)
        {
            entries.Add(new TestPackageEntry(AddonContentDigest.SignatureFile, signature));
        }
        using var buffer = new MemoryStream();
        using (var zip = new ZipArchive(buffer, ZipArchiveMode.Create, leaveOpen: true))
        {
            foreach (var entry in entries)
            {
                var zipEntry = zip.CreateEntry(entry.Path, CompressionLevel.Optimal);
                zipEntry.LastWriteTime = EntryTime;
                zipEntry.ExternalAttributes = entry.ExternalAttributes;
                using var stream = zipEntry.Open();
                stream.Write(entry.Content);
            }
        }
        return buffer.ToArray();
    }

    /// <summary>Writes the package to <paramref name="path"/> and returns the path.</summary>
    public static string Write(string path, string folder, TestPackageOptions? options = null)
    {
        System.IO.File.WriteAllBytes(path, Build(folder, options));
        return path;
    }

    /// <summary>A deterministic Ed25519 key: the 32-byte seed is <paramref name="seed"/> repeated.</summary>
    public static Ed25519PrivateKeyParameters Key(byte seed) => new(Enumerable.Repeat(seed, 32).ToArray());

    /// <summary>The base64 SubjectPublicKeyInfo of the key, as a repository's <c>publisherKeys[].ed25519</c>.</summary>
    public static string PublicKey(Ed25519PrivateKeyParameters key) =>
        Convert.ToBase64String(SubjectPublicKeyInfoFactory.CreateSubjectPublicKeyInfo(key.GeneratePublicKey()).GetDerEncoded());

    public static PublisherKey TrustedKey(Ed25519PrivateKeyParameters key) => PublisherKey.Parse(PublicKey(key));

    /// <summary>The <c>signature.json</c> text signing <paramref name="signedText"/>.</summary>
    public static string SignatureJsonFor(string signedText, Ed25519PrivateKeyParameters key)
    {
        var signer = new Ed25519Signer();
        signer.Init(true, key);
        var message = Encoding.UTF8.GetBytes(signedText);
        signer.BlockUpdate(message, 0, message.Length);
        return JsonSerializer.Serialize(new
        {
            key = TrustedKey(key).Fingerprint,
            signature = Convert.ToBase64String(signer.GenerateSignature()),
        });
    }

    private static List<TestPackageEntry> ReadFolder(string folder, TestPackageOptions options)
    {
        var root = Path.GetFullPath(folder);
        var entries = new List<TestPackageEntry>();
        foreach (var path in Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories).Order(StringComparer.Ordinal))
        {
            var relative = Path.GetRelativePath(root, path).Replace(Path.DirectorySeparatorChar, '/');
            var content = System.IO.File.ReadAllBytes(path);
            if (relative == AddonContentDigest.ManifestFile)
            {
                if (options.OmitManifest)
                {
                    continue;
                }
                if (options.ManifestVersion is { } version)
                {
                    var manifest = JsonNode.Parse(content)!.AsObject();
                    manifest["version"] = version;
                    content = Encoding.UTF8.GetBytes(manifest.ToJsonString());
                }
            }
            entries.Add(new TestPackageEntry(relative, content));
        }
        return entries;
    }

    private static byte[] Sign(List<TestPackageEntry> entries, Ed25519PrivateKeyParameters key)
    {
        var files = entries.Select(e => new AddonPackageFile(e.Path, AddonContentDigest.Sha256Hex(e.Content), e.Content.Length));
        return Encoding.UTF8.GetBytes(SignatureJsonFor(AddonContentDigest.FromFiles(files).SignedText, key));
    }
}
