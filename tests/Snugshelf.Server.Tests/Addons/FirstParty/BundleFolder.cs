using System.Text.Json.Nodes;
using Org.BouncyCastle.Crypto.Parameters;
using Snugshelf.Server.Addons.FirstParty;
using Snugshelf.Server.Addons.Packages;
using Snugshelf.Server.Tests.Addons.Packages;

namespace Snugshelf.Server.Tests.Addons.FirstParty;

/// <summary>A temporary first-party bundle folder with package sources next to it; deleted on dispose.</summary>
internal sealed class BundleFolder : IDisposable
{
    public static readonly Ed25519PrivateKeyParameters KeyOne = TestPackages.Key(41);

    private int _sources;

    public BundleFolder()
    {
        Root = Path.Combine(Path.GetTempPath(), "snugshelf-bundle-" + Guid.NewGuid().ToString("N"));
        Bundle = Path.Combine(Root, "first-party");
        Directory.CreateDirectory(Root);
    }

    public string Root { get; }

    public string Bundle { get; }

    public void WriteKey(Ed25519PrivateKeyParameters key)
    {
        Directory.CreateDirectory(Bundle);
        File.WriteAllText(Path.Combine(Bundle, FirstPartyBundle.KeyFile), TestPackages.PublicKey(key) + "\n");
    }

    /// <summary>Writes a package signed by <see cref="KeyOne"/>; returns the content digest of its source folder.</summary>
    public string WritePackage(string fileName, string addonId, string version, TestPackageOptions? options = null)
    {
        var manifest = new JsonObject
        {
            ["id"] = addonId,
            ["version"] = version,
            ["contract"] = ">=1.0 <2",
            ["entry"] = new JsonObject { ["assembly"] = "Fixture.dll", ["type"] = "Fixture.Addon" },
            ["names"] = new JsonObject { ["en"] = "Fixture" },
        };
        var source = Source(manifest.ToJsonString(), version);
        Directory.CreateDirectory(Bundle);
        TestPackages.Write(Path.Combine(Bundle, fileName), source, options ?? new TestPackageOptions { SigningKey = KeyOne });
        return options?.OmitManifest == true ? "" : Digest(source);
    }

    /// <summary>Writes an unsigned package whose <c>addon.json</c> is <paramref name="manifestJson"/> verbatim.</summary>
    public void WriteRawManifestPackage(string fileName, string manifestJson)
    {
        var source = Source(manifestJson, "raw");
        Directory.CreateDirectory(Bundle);
        TestPackages.Write(Path.Combine(Bundle, fileName), source);
    }

    private string Source(string manifestJson, string marker)
    {
        var folder = Path.Combine(Root, "sources", (++_sources).ToString(System.Globalization.CultureInfo.InvariantCulture));
        Directory.CreateDirectory(Path.Combine(folder, "lib"));
        File.WriteAllText(Path.Combine(folder, AddonContentDigest.ManifestFile), manifestJson);
        File.WriteAllText(Path.Combine(folder, "Fixture.dll"), "placeholder " + marker);
        File.WriteAllText(Path.Combine(folder, "lib", "data.txt"), "data " + marker);
        return folder;
    }

    /// <summary>The digest of the source files, hashed here (not through the bundle's zip reading).</summary>
    private static string Digest(string folder)
    {
        var files = Directory.EnumerateFiles(folder, "*", SearchOption.AllDirectories).Select(path =>
            new AddonPackageFile(Path.GetRelativePath(folder, path).Replace(Path.DirectorySeparatorChar, '/'),
                AddonContentDigest.Sha256Hex(File.ReadAllBytes(path)), new FileInfo(path).Length));
        return AddonContentDigest.FromFiles(files).Digest;
    }

    public void Dispose()
    {
        if (Directory.Exists(Root))
            Directory.Delete(Root, recursive: true);
    }
}
