using System.Text;
using Snugshelf.Server.Addons.Packages;

namespace Snugshelf.Server.Tests.Addons.Packages;

public sealed class AddonContentDigestTests
{
    private const string GoldenSignedText =
        "snugshelf-addon-v1\n"
        + "manifest eaeae63172595dae67292cb517a525e7a27c14fc8f14c8b93e48bb0530c65e66\n"
        + "eaeae63172595dae67292cb517a525e7a27c14fc8f14c8b93e48bb0530c65e66 addon.json\n"
        + "dd56de4137951d9c92681b03416ec15f886b4482a27e3a517d32f085244cbe5d lib/Golden.dll\n";

    private const string GoldenDigest = "677090a19de4cfde7f6379a927388a86f5a5f8ec42cda63adb38019a777c5b56";

    [Fact]
    public async Task Golden_two_file_package_has_the_fixed_signed_text_and_digest()
    {
        using var folder = PackageFolder.Golden();
        using var package = new MemoryStream(TestPackages.Build(folder.Source));

        var content = await AddonContentDigest.FromZipAsync(package, TestContext.Current.CancellationToken);

        Assert.Equal(GoldenSignedText, content.SignedText);
        Assert.Equal(GoldenDigest, content.Digest);
    }

    [Fact]
    public async Task Zip_extracted_and_folder_digest_are_equal()
    {
        var ct = TestContext.Current.CancellationToken;
        using var folder = PackageFolder.Golden();
        folder.Add("translations/de.json", "{}");
        folder.Add("Z.dll", "z");
        var bytes = TestPackages.Build(folder.Source, new TestPackageOptions { SigningKey = TestPackages.Key(7) });

        var fromZip = await AddonContentDigest.FromZipAsync(new MemoryStream(bytes), ct);
        var extracted = Assert.IsType<AddonPackageExtracted>(await AddonPackageReader.ExtractAsync(
            new MemoryStream(bytes), folder.Staging, AddonPackageLimits.ForMaxPackageMiB(1), ct));
        var fromFolder = await AddonContentDigest.FromFolderAsync(folder.Staging, ct);

        Assert.Equal(fromZip, fromFolder);
        Assert.Equal(fromZip, extracted.Content);
        Assert.Equal(
            ["Z.dll", "addon.json", "lib/Golden.dll", "translations/de.json"],
            fromZip.SignedText.Split('\n').Skip(2).Where(l => l.Length > 0).Select(l => l[65..]));
    }

    [Fact]
    public async Task Root_signature_is_left_out_but_a_nested_one_counts()
    {
        var ct = TestContext.Current.CancellationToken;
        using var folder = PackageFolder.Golden();
        var unsigned = await AddonContentDigest.FromZipAsync(new MemoryStream(TestPackages.Build(folder.Source)), ct);
        var rootSigned = await AddonContentDigest.FromZipAsync(new MemoryStream(TestPackages.Build(folder.Source,
            new TestPackageOptions { SignatureJson = """{"key":"x","signature":"y"}""" })), ct);
        folder.Add("x/signature.json", "{}");

        var nested = await AddonContentDigest.FromZipAsync(new MemoryStream(TestPackages.Build(folder.Source)), ct);

        Assert.Equal(GoldenDigest, unsigned.Digest);
        Assert.Equal(GoldenDigest, rootSigned.Digest);
        Assert.EndsWith(
            "44136fa355b3678a1146ad16f7e8649e94fb4fc21fe77e8310c060f61caaff8a x/signature.json\n", nested.SignedText);
        Assert.NotEqual(GoldenDigest, nested.Digest);
    }

    [Fact]
    public async Task Folder_digest_changes_with_a_changed_or_added_file()
    {
        var ct = TestContext.Current.CancellationToken;
        using var folder = PackageFolder.Golden();
        Assert.Equal(GoldenDigest, (await AddonContentDigest.FromFolderAsync(folder.Source, ct)).Digest);

        await File.AppendAllTextAsync(Path.Combine(folder.Source, "lib/Golden.dll"), "!", ct);
        var changed = await AddonContentDigest.FromFolderAsync(folder.Source, ct);
        File.WriteAllText(Path.Combine(folder.Source, "lib/Golden.dll"), "golden");
        folder.Add("extra.txt", "");
        var added = await AddonContentDigest.FromFolderAsync(folder.Source, ct);

        Assert.NotEqual(GoldenDigest, changed.Digest);
        Assert.NotEqual(GoldenDigest, added.Digest);
        Assert.Contains("e3b0c44298fc1c149afbf4c8996fb92427ae41e4649b934ca495991b7852b855 extra.txt\n", added.SignedText);
    }

    [Fact]
    public void Files_without_a_manifest_have_no_digest()
    {
        var files = new[] { new AddonPackageFile("lib/a.dll", AddonContentDigest.Sha256Hex(Encoding.UTF8.GetBytes("a")), 1) };

        Assert.Throws<InvalidDataException>(() => AddonContentDigest.FromFiles(files));
    }
}
